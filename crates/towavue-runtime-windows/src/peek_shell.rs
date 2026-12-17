//! Peek's per-user Shell registration (Default apps, Open with) and the
//! one-click "make Peek the default" flow.
//!
//! Windows does not let an app change file defaults by itself; it only lets the
//! app register its capabilities and open the Default apps page for itself,
//! where Windows 11 offers a single "Set default" button for every type.
use std::io;
use std::path::Path;
use windows::Win32::Foundation::{ERROR_SUCCESS, WIN32_ERROR};
use windows::Win32::System::Registry::{
    HKEY, HKEY_CURRENT_USER, KEY_WRITE, REG_OPTION_NON_VOLATILE, REG_SZ, RegCloseKey,
    RegCreateKeyExW, RegDeleteKeyValueW, RegDeleteTreeW, RegSetValueExW,
};
use windows::Win32::UI::Shell::{SHCNE_ASSOCCHANGED, SHCNF_IDLIST, SHChangeNotify, ShellExecuteW};
use windows::Win32::UI::WindowsAndMessaging::SW_SHOWNORMAL;
use windows::core::{HSTRING, PCWSTR, w};

pub const APP_NAME: &str = "Peek";
const CAPABILITIES: &str = r"Software\Peek\Capabilities";
const APPLICATION: &str = r"Software\Classes\Applications\peek.exe";

pub const IMAGE_EXTENSIONS: &[&str] = &[
    "apng", "avif", "bmp", "gif", "jfif", "jpe", "jpeg", "jpg", "png", "tif", "tiff", "webp",
];
pub const VIDEO_EXTENSIONS: &[&str] = &[
    "3gp", "avi", "m2ts", "m4v", "mkv", "mov", "mp4", "mpeg", "mpg", "mts", "ogv", "ts", "webm",
    "wmv",
];
pub const AUDIO_EXTENSIONS: &[&str] = &[
    "aac", "aiff", "alac", "flac", "m4a", "mp3", "oga", "ogg", "opus", "wav", "wma",
];

fn groups() -> [(&'static str, &'static [&'static str], i32); 3] {
    // Icon indexes are the stable PE icon resources in assets/windows.rc.
    [
        ("Image", IMAGE_EXTENSIONS, 2),
        ("Video", VIDEO_EXTENSIONS, 3),
        ("Audio", AUDIO_EXTENSIONS, 4),
    ]
}

fn check(status: WIN32_ERROR) -> io::Result<()> {
    if status == ERROR_SUCCESS {
        Ok(())
    } else {
        Err(io::Error::from_raw_os_error(status.0 as i32))
    }
}

fn set(path: &str, name: &str, value: &str) -> io::Result<()> {
    let mut key = HKEY::default();
    // SAFETY: HKCU subkey creation with owned NUL-terminated strings; the
    // handle is closed below on every path.
    unsafe {
        check(RegCreateKeyExW(
            HKEY_CURRENT_USER,
            &HSTRING::from(path),
            None,
            PCWSTR::null(),
            REG_OPTION_NON_VOLATILE,
            KEY_WRITE,
            None,
            &mut key,
            None,
        ))?;
    }
    let data: Vec<u16> = value.encode_utf16().chain(std::iter::once(0)).collect();
    let bytes = unsafe { std::slice::from_raw_parts(data.as_ptr().cast::<u8>(), data.len() * 2) };
    let name = HSTRING::from(name);
    // SAFETY: key is a live handle; data is a NUL-terminated UTF-16 buffer.
    let result = unsafe {
        check(RegSetValueExW(
            key,
            if name.is_empty() { PCWSTR::null() } else { PCWSTR(name.as_ptr()) },
            None,
            REG_SZ,
            Some(bytes),
        ))
    };
    unsafe {
        let _ = RegCloseKey(key);
    }
    result
}

fn delete_tree(path: &str) {
    // SAFETY: removes only Peek-owned subtrees beneath HKCU; a missing key is fine.
    let _ = unsafe { RegDeleteTreeW(HKEY_CURRENT_USER, &HSTRING::from(path)) };
}

fn delete_value(path: &str, name: &str) {
    // SAFETY: removes a single named value beneath HKCU.
    unsafe {
        let _ = RegDeleteKeyValueW(HKEY_CURRENT_USER, &HSTRING::from(path), &HSTRING::from(name));
    }
}

fn notify_shell() {
    // SAFETY: documented broadcast with no item pointers.
    unsafe { SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, None, None) };
}

/// Writes Peek's capabilities, ProgIDs and Open-with entries for the current
/// user. It never writes UserChoice: existing defaults stay untouched.
pub fn register(executable: &Path) -> io::Result<()> {
    let exe = executable.display().to_string();
    let open = format!("\"{exe}\" -- \"%1\"");
    let window = format!("\"{exe}\" --new-window -- \"%1\"");
    let icon = format!("\"{exe}\",0");
    set(CAPABILITIES, "ApplicationName", APP_NAME)?;
    set(CAPABILITIES, "ApplicationDescription", "Fast photo and video viewer")?;
    set(CAPABILITIES, "ApplicationIcon", &icon)?;
    set(r"Software\RegisteredApplications", APP_NAME, CAPABILITIES)?;
    set(APPLICATION, "FriendlyAppName", APP_NAME)?;
    set(&format!(r"{APPLICATION}\shell\open\command"), "", &open)?;
    for (kind, extensions, icon_index) in groups() {
        for extension in extensions {
            let progid = format!("Peek.{extension}");
            let class = format!(r"Software\Classes\{progid}");
            set(&class, "", &format!("{} {}", extension.to_uppercase(), kind.to_lowercase()))?;
            set(&format!(r"{class}\DefaultIcon"), "", &format!("\"{exe}\",-{icon_index}"))?;
            set(&format!(r"{class}\Application"), "ApplicationName", APP_NAME)?;
            set(&format!(r"{class}\Application"), "ApplicationIcon", &icon)?;
            set(&format!(r"{class}\shell"), "", "open")?;
            set(&format!(r"{class}\shell\open\command"), "", &open)?;
            set(&format!(r"{class}\shell\peek.newwindow"), "", "Open in new Peek window")?;
            set(&format!(r"{class}\shell\peek.newwindow"), "Icon", &icon)?;
            set(&format!(r"{class}\shell\peek.newwindow\command"), "", &window)?;
            set(&format!(r"Software\Classes\.{extension}\OpenWithProgids"), &progid, "")?;
            set(&format!(r"{APPLICATION}\SupportedTypes"), &format!(".{extension}"), "")?;
            set(&format!(r"{CAPABILITIES}\FileAssociations"), &format!(".{extension}"), &progid)?;
        }
    }
    notify_shell();
    Ok(())
}

/// Removes everything [`register`] wrote.
pub fn unregister() {
    for (_, extensions, _) in groups() {
        for extension in extensions {
            let progid = format!("Peek.{extension}");
            delete_tree(&format!(r"Software\Classes\{progid}"));
            delete_value(&format!(r"Software\Classes\.{extension}\OpenWithProgids"), &progid);
        }
    }
    delete_value(r"Software\RegisteredApplications", APP_NAME);
    delete_tree(r"Software\Peek\Capabilities");
    delete_tree(APPLICATION);
    notify_shell();
}

/// Registers the running executable, then opens Windows Settings on Peek's
/// own Default apps page (Windows 11 shows one "Set default" button there).
pub fn open_default_apps_settings() -> io::Result<()> {
    register(&std::env::current_exe()?)?;
    let uri = HSTRING::from(format!("ms-settings:defaultapps?registeredAppUser={APP_NAME}"));
    // SAFETY: fixed verb and an ms-settings URI built from a constant name.
    let result = unsafe {
        ShellExecuteW(None, w!("open"), &uri, PCWSTR::null(), PCWSTR::null(), SW_SHOWNORMAL)
    };
    if result.0 as isize <= 32 {
        // Older builds without the query string: open the general page.
        unsafe {
            ShellExecuteW(
                None,
                w!("open"),
                w!("ms-settings:defaultapps"),
                PCWSTR::null(),
                PCWSTR::null(),
                SW_SHOWNORMAL,
            )
        };
    }
    Ok(())
}
