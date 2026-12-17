//! Peek: local read cache for media on network shares (UNC paths and mapped
//! network drives).
//!
//! Seeking reads many small blocks; on SMB each costs a network round trip, so
//! seeks on a NAS took 0.5-5 s versus ~0.3 s locally. When playback opens a
//! network file, a background copy starts into `%LOCALAPPDATA%\Peek\net-cache`.
//! Once complete, decoders open the local copy instead. The original stays the
//! file the user sees, renames, deletes and exports; the copy is only read.
//! The source is opened with full sharing, so it never blocks rename/delete on
//! the share. Entries are keyed by path, size and modification time, so a
//! changed source is never served stale.
use std::collections::HashSet;
use std::fs::{self, File, OpenOptions};
use std::io::{self, Read, Write};
use std::os::windows::fs::OpenOptionsExt;
use std::path::{Path, PathBuf};
use std::sync::{Mutex, OnceLock};
use std::time::UNIX_EPOCH;

/// Larger sources stream from the share as before.
const MAX_FILE_BYTES: u64 = 4 * 1024 * 1024 * 1024;
/// Total cache size kept on disk; oldest entries are removed first.
const MAX_CACHE_BYTES: u64 = 8 * 1024 * 1024 * 1024;
const FILE_SHARE_READ: u32 = 0x1;
const FILE_SHARE_WRITE: u32 = 0x2;
const FILE_SHARE_DELETE: u32 = 0x4;

fn in_progress() -> &'static Mutex<HashSet<PathBuf>> {
    static SET: OnceLock<Mutex<HashSet<PathBuf>>> = OnceLock::new();
    SET.get_or_init(Default::default)
}

fn directory() -> Option<PathBuf> {
    Some(PathBuf::from(std::env::var_os("LOCALAPPDATA")?).join("Peek").join("net-cache"))
}

/// UNC paths (`\\server\share`, `\\?\UNC\...`) and drive letters Windows
/// reports as remote (mapped network drives).
pub fn is_network(path: &Path) -> bool {
    let text = path.as_os_str().to_string_lossy();
    if let Some(rest) = text.strip_prefix(r"\\?\") {
        return rest.len() >= 4 && rest[..4].eq_ignore_ascii_case("UNC\\");
    }
    if text.starts_with(r"\\") {
        return true;
    }
    let bytes = text.as_bytes();
    if bytes.len() >= 2 && bytes[1] == b':' && bytes[0].is_ascii_alphabetic() {
        let root: Vec<u16> = format!("{}:\\", bytes[0] as char)
            .encode_utf16()
            .chain(Some(0))
            .collect();
        // SAFETY: NUL-terminated root such as "Z:\".
        let kind = unsafe {
            windows::Win32::Storage::FileSystem::GetDriveTypeW(windows::core::PCWSTR(root.as_ptr()))
        };
        return kind == 4; // DRIVE_REMOTE
    }
    false
}

fn entry_name(path: &Path, size: u64, modified: u128) -> String {
    let key = format!(
        "{}|{size}|{modified}",
        path.as_os_str().to_string_lossy().to_lowercase()
    );
    let hash = crc32fast::hash(key.as_bytes());
    let second = crc32fast::hash(key.chars().rev().collect::<String>().as_bytes());
    let extension = path
        .extension()
        .and_then(|extension| extension.to_str())
        .filter(|extension| extension.len() <= 8 && extension.chars().all(|c| c.is_ascii_alphanumeric()))
        .unwrap_or("bin");
    format!("{hash:08x}{second:08x}.{extension}")
}

fn entry_for(path: &Path) -> Option<(PathBuf, u64)> {
    let metadata = fs::metadata(path).ok()?;
    if !metadata.is_file() || metadata.len() == 0 || metadata.len() > MAX_FILE_BYTES {
        return None;
    }
    let modified = metadata
        .modified()
        .ok()?
        .duration_since(UNIX_EPOCH)
        .ok()?
        .as_nanos();
    Some((directory()?.join(entry_name(path, metadata.len(), modified)), metadata.len()))
}

/// The path decoders should open: the completed local copy of a network
/// source, or the source itself. Starts the background copy when needed.
pub fn playback_source(path: &Path) -> PathBuf {
    if !is_network(path) {
        return path.to_owned();
    }
    let Some((entry, size)) = entry_for(path) else {
        return path.to_owned();
    };
    if fs::metadata(&entry).is_ok_and(|metadata| metadata.len() == size) {
        // Touch so pruning keeps recently used entries.
        let _ = File::options()
            .write(true)
            .open(&entry)
            .and_then(|file| file.set_modified(std::time::SystemTime::now()));
        return entry;
    }
    start_copy(path.to_owned(), entry, size);
    path.to_owned()
}

/// True when a completed local copy now exists for this network source.
pub fn cached_copy_ready(path: &Path) -> bool {
    is_network(path)
        && entry_for(path)
            .is_some_and(|(entry, size)| fs::metadata(entry).is_ok_and(|m| m.len() == size))
}

fn start_copy(source: PathBuf, entry: PathBuf, size: u64) {
    if !in_progress().lock().expect("net cache state").insert(entry.clone()) {
        return;
    }
    let key = entry.clone();
    let spawned = std::thread::Builder::new()
        .name("peek-net-cache".into())
        .spawn(move || {
            if let Err(error) = copy(&source, &entry, size) {
                crate::diagnostic!(
                    "Peek: network cache copy failed for {}: {error}",
                    source.display()
                );
            }
            in_progress().lock().expect("net cache state").remove(&entry);
            prune();
        });
    if spawned.is_err() {
        in_progress().lock().expect("net cache state").remove(&key);
    }
}

fn copy(source: &Path, entry: &Path, size: u64) -> io::Result<()> {
    let parent = entry.parent().ok_or_else(|| io::Error::other("cache path"))?;
    fs::create_dir_all(parent)?;
    let partial = entry.with_extension("part");
    let mut input = OpenOptions::new()
        .read(true)
        .share_mode(FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE)
        .open(source)?;
    let mut output = File::create(&partial)?;
    let mut buffer = vec![0u8; 4 * 1024 * 1024];
    let mut copied = 0u64;
    loop {
        let read = input.read(&mut buffer)?;
        if read == 0 {
            break;
        }
        output.write_all(&buffer[..read])?;
        copied += read as u64;
    }
    drop(input);
    output.flush()?;
    drop(output);
    if copied != size {
        let _ = fs::remove_file(&partial);
        return Err(io::Error::other("source changed while copying"));
    }
    fs::rename(&partial, entry)
}

fn prune() {
    let Some(directory) = directory() else { return };
    let Ok(entries) = fs::read_dir(&directory) else { return };
    let mut files: Vec<(std::time::SystemTime, u64, PathBuf)> = entries
        .flatten()
        .filter(|entry| entry.path().extension().is_none_or(|extension| extension != "part"))
        .filter_map(|entry| {
            let metadata = entry.metadata().ok()?;
            if !metadata.is_file() {
                return None;
            }
            Some((metadata.modified().ok()?, metadata.len(), entry.path()))
        })
        .collect();
    let mut total: u64 = files.iter().map(|(_, size, _)| size).sum();
    files.sort_by_key(|(modified, _, _)| *modified);
    for (_, size, path) in files {
        if total <= MAX_CACHE_BYTES {
            break;
        }
        if fs::remove_file(&path).is_ok() {
            total = total.saturating_sub(size);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn recognizes_unc_and_local_paths() {
        assert!(is_network(Path::new(r"\\server\share\clip.mp4")));
        assert!(is_network(Path::new(r"\\?\UNC\server\share\clip.mp4")));
        assert!(!is_network(Path::new(r"\\?\C:\videos\clip.mp4")));
        assert!(!is_network(Path::new(r"C:\Windows\notepad.exe")));
    }

    #[test]
    fn entry_names_change_with_size_and_time() {
        let path = Path::new(r"\\server\share\clip.mp4");
        let a = entry_name(path, 10, 1);
        assert_ne!(a, entry_name(path, 11, 1));
        assert_ne!(a, entry_name(path, 10, 2));
        assert!(a.ends_with(".mp4"));
    }
}
