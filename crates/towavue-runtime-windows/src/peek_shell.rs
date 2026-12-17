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

fn groups() -> impl Iterator<Item = (&'static str, &'static [&'static str], i32)> {
    // Same list the viewer opens. Icon indexes are the PE icon resources in
    // assets/windows.rc.
    towavue_core::MediaKind::EXTENSIONS
        .iter()
        .map(|(kind, extensions)| match kind {
            towavue_core::MediaKind::Image => ("Image", *extensions, 2),
            towavue_core::MediaKind::Video => ("Video", *extensions, 3),
            towavue_core::MediaKind::Audio => ("Audio", *extensions, 4),
        })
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

/// Opens Windows Settings on Peek's own Default apps page (per-type list).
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

/// Result of [`make_default`].
#[derive(Clone, Debug)]
pub enum DefaultOutcome {
    /// Peek is now the default for `set` types; `failed` lists any that Windows refused.
    Set { set: usize, failed: Vec<String> },
    /// The one-click path is unavailable here; Windows Settings was opened instead.
    OpenedSettings(String),
}

/// Makes Peek the default app for every supported type in one step.
///
/// Windows has no API for this. Peek registers its ProgIds, then runs the
/// bundled `peek-defaults.ps1`, which uses PS-SFTA (MIT) to write the per-user
/// UserChoice / UserChoiceLatest entries with the hash Windows checks. If that
/// script is missing or Windows uses a scheme it does not know, Peek opens its
/// Default apps page in Settings instead. Blocking: call from a worker thread.
pub fn make_default() -> io::Result<DefaultOutcome> {
    use std::os::windows::process::CommandExt;
    const CREATE_NO_WINDOW: u32 = 0x0800_0000;
    let executable = std::env::current_exe()?;
    register(&executable)?;
    let script = executable
        .parent()
        .map(|directory| directory.join("peek-defaults.ps1"))
        .filter(|path| path.is_file());
    let fallback = |reason: String| -> io::Result<DefaultOutcome> {
        open_default_apps_settings()?;
        Ok(DefaultOutcome::OpenedSettings(reason))
    };
    let Some(script) = script else {
        return fallback("peek-defaults.ps1 is not installed next to peek.exe".into());
    };
    let extensions: Vec<&str> = groups()
        .flat_map(|(_, extensions, _)| extensions.iter().copied())
        .collect();
    let output = std::process::Command::new("powershell.exe")
        .args(["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File"])
        .arg(&script)
        .arg("-Extensions")
        .arg(extensions.join(","))
        .creation_flags(CREATE_NO_WINDOW)
        .output();
    let output = match output {
        Ok(output) => output,
        Err(error) => return fallback(format!("PowerShell could not start: {error}")),
    };
    let text = String::from_utf8_lossy(&output.stdout);
    let line = text.lines().rev().find(|line| line.starts_with("ok=")).unwrap_or("");
    let set = line
        .strip_prefix("ok=")
        .and_then(|rest| rest.split_whitespace().next())
        .and_then(|count| count.parse::<usize>().ok())
        .unwrap_or(0);
    let failed = line
        .split_once("failed=")
        .map(|(_, list)| {
            list.split(',')
                .filter(|item| !item.trim().is_empty())
                .map(|item| item.trim().to_owned())
                .collect()
        })
        .unwrap_or_default();
    notify_shell();
    if set == 0 {
        let detail = text.trim().lines().last().unwrap_or("no output").to_owned();
        return fallback(detail);
    }
    Ok(DefaultOutcome::Set { set, failed })
}
