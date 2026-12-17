//! Peek's updater: GitHub Releases of `minhhoang140800/Peek`.
//!
//! Each release carries `Peek-Update.txt` (version, size, SHA-256) and
//! `Peek-Setup.exe` (Inno Setup, per-user). The worker downloads and verifies
//! the installer, and on commit starts it silently with `/RELAUNCH`; the app
//! then exits through the existing coordinated-exit flow.
//!
//! It keeps the public surface of the original towavue service so the window
//! host's update notice, Install / Next launch choices and exit flow are reused.
use super::{UpdatePhase, service::UpdateEvent};
use crate::Cancellation;
use std::{
    fs::{self, File},
    io::{self, Read, Write},
    path::{Path, PathBuf},
    sync::mpsc,
    thread,
};
use towavue_core::release::ReleaseVersion;

pub const REPOSITORY: &str = "https://github.com/minhhoang140800/Peek";
const MANIFEST: &str = "Peek-Update.txt";
const SETUP: &str = "Peek-Setup.exe";
const UNINSTALL_KEY: &str = r"Software\Microsoft\Windows\CurrentVersion\Uninstall\Peek_is1";
const MAX_SETUP_BYTES: u64 = 1024 * 1024 * 1024;

enum Request {
    Check(bool),
    Defer,
    Prepare(u64, Cancellation),
    Commit(u64),
    Cancel(u64),
    Stop,
}

pub struct UpdateService {
    sender: mpsc::Sender<Request>,
    cancel: Cancellation,
    operation: Option<(u64, Cancellation)>,
    thread: thread::JoinHandle<()>,
}

impl UpdateService {
    /// Invoke once for a primary application host. Copies that are not the
    /// installed Peek (development builds, portable copies) report Disabled.
    pub fn start(
        installed: ReleaseVersion,
        _initial_path: Option<PathBuf>,
        notify: impl Fn(UpdateEvent) + Send + 'static,
    ) -> io::Result<Self> {
        let (sender, receiver) = mpsc::channel();
        let cancel = Cancellation::default();
        let worker_cancel = cancel.clone();
        let thread = thread::Builder::new()
            .name("peek-updates".into())
            .spawn(move || {
                let Some(store) = Store::discover() else {
                    notify(UpdateEvent::Disabled);
                    return;
                };
                run(store, installed, receiver, worker_cancel, &notify);
            })?;
        Ok(Self {
            sender,
            cancel,
            operation: None,
            thread,
        })
    }

    pub fn check(&self, manual: bool) {
        let _ = self.sender.send(Request::Check(manual));
    }
    pub fn defer(&self) {
        let _ = self.sender.send(Request::Defer);
    }
    pub fn prepare(&mut self, token: u64) {
        let cancel = Cancellation::default();
        self.operation = Some((token, cancel.clone()));
        let _ = self.sender.send(Request::Prepare(token, cancel));
    }
    pub fn commit(&self, token: u64) {
        let _ = self.sender.send(Request::Commit(token));
    }
    pub fn cancel_install(&mut self, token: u64) {
        if self.operation.as_ref().is_some_and(|(id, _)| *id == token)
            && let Some((_, cancel)) = self.operation.take()
        {
            cancel.cancel();
        }
        let _ = self.sender.send(Request::Cancel(token));
    }
    pub fn shutdown(&mut self) {
        self.cancel.cancel();
        if let Some((_, cancel)) = self.operation.take() {
            cancel.cancel();
        }
        let _ = self.sender.send(Request::Stop);
    }
    pub fn is_finished(&self) -> bool {
        self.thread.is_finished()
    }
}

impl Drop for UpdateService {
    fn drop(&mut self) {
        self.shutdown();
    }
}

/// `Peek-Update.txt`: `peek-update-v1`, then `version=`, `bytes=`, `sha256=`.
#[derive(Clone, Debug, PartialEq)]
pub struct Manifest {
    pub version: ReleaseVersion,
    pub bytes: u64,
    pub sha256: String,
}

impl Manifest {
    pub fn parse(text: &str) -> Option<Self> {
        let mut lines = text.lines().map(str::trim).filter(|line| !line.is_empty());
        if lines.next()? != "peek-update-v1" {
            return None;
        }
        let (mut version, mut bytes, mut sha256) = (None, None, None);
        for line in lines {
            let (key, value) = line.split_once('=')?;
            match key.trim() {
                "version" => version = value.trim().parse::<ReleaseVersion>().ok(),
                "bytes" => bytes = value.trim().parse::<u64>().ok(),
                "sha256" => {
                    let value = value.trim().to_ascii_lowercase();
                    if value.len() == 64 && value.bytes().all(|b| b.is_ascii_hexdigit()) {
                        sha256 = Some(value);
                    }
                }
                _ => {}
            }
        }
        let bytes = bytes.filter(|bytes| (1..=MAX_SETUP_BYTES).contains(bytes))?;
        Some(Self {
            version: version?,
            bytes,
            sha256: sha256?,
        })
    }

    fn setup_url(&self) -> String {
        format!("{REPOSITORY}/releases/download/v{}/{SETUP}", self.version)
    }
}

struct Store {
    directory: PathBuf,
}

struct Cached {
    version: ReleaseVersion,
    phase: UpdatePhase,
    setup: PathBuf,
}

fn registry_install_location() -> Option<PathBuf> {
    use windows::Win32::System::Registry::{
        HKEY_CURRENT_USER, RRF_RT_REG_SZ, RRF_SUBKEY_WOW6464KEY, RegGetValueW,
    };
    use windows::core::{HSTRING, w};
    let mut buffer = vec![0u16; 4096];
    let mut bytes = (buffer.len() * 2) as u32;
    // SAFETY: bounded UTF-16 output for a fixed HKCU value.
    let status = unsafe {
        RegGetValueW(
            HKEY_CURRENT_USER,
            &HSTRING::from(UNINSTALL_KEY),
            w!("InstallLocation"),
            RRF_RT_REG_SZ | RRF_SUBKEY_WOW6464KEY,
            None,
            Some(buffer.as_mut_ptr().cast()),
            Some(&mut bytes),
        )
    };
    status.ok().ok()?;
    let length = (bytes as usize / 2).min(buffer.len());
    let text = String::from_utf16(&buffer[..length]).ok()?;
    let text = text.trim_end_matches('\0').trim_end_matches('\\');
    (!text.is_empty()).then(|| PathBuf::from(text))
}

impl Store {
    fn discover() -> Option<Self> {
        let installed = registry_install_location()?;
        let executable = std::env::current_exe().ok()?.canonicalize().ok()?;
        if installed.join("peek.exe").canonicalize().ok()? != executable {
            return None;
        }
        let local = std::env::var_os("LOCALAPPDATA")?;
        let directory = PathBuf::from(local).join("Peek").join("updates");
        fs::create_dir_all(&directory).ok()?;
        Some(Self { directory })
    }

    fn setup_path(&self, version: ReleaseVersion) -> PathBuf {
        self.directory.join(format!("Peek-Setup-{version}.exe"))
    }

    fn marker(&self) -> PathBuf {
        self.directory.join("next-launch.txt")
    }

    /// The newest verified installer newer than `installed`, if any. Older
    /// leftovers are removed.
    fn load(&self, installed: ReleaseVersion) -> Option<Cached> {
        let mut best: Option<(ReleaseVersion, PathBuf)> = None;
        for entry in fs::read_dir(&self.directory).ok()?.flatten() {
            let name = entry.file_name().to_string_lossy().into_owned();
            let Some(version) = name
                .strip_prefix("Peek-Setup-")
                .and_then(|rest| rest.strip_suffix(".exe"))
                .and_then(|text| text.parse::<ReleaseVersion>().ok())
            else {
                continue;
            };
            if version <= installed {
                let _ = fs::remove_file(entry.path());
                let _ = fs::remove_file(entry.path().with_extension("sha256"));
                continue;
            }
            if best.as_ref().is_none_or(|(current, _)| version > *current) {
                best = Some((version, entry.path()));
            }
        }
        let (version, setup) = best?;
        let expected = fs::read_to_string(setup.with_extension("sha256")).ok()?;
        if sha256_file(&setup).ok()? != expected.trim() {
            let _ = fs::remove_file(&setup);
            return None;
        }
        let deferred = fs::read_to_string(self.marker())
            .ok()
            .is_some_and(|text| text.trim() == version.to_string());
        Some(Cached {
            version,
            phase: if deferred {
                UpdatePhase::NextLaunch
            } else {
                UpdatePhase::Ready
            },
            setup,
        })
    }

    fn download(&self, manifest: &Manifest, cancel: &Cancellation) -> io::Result<Cached> {
        let target = self.setup_path(manifest.version);
        let partial = target.with_extension("part");
        {
            let mut file = File::create(&partial)?;
            super::http::get(&manifest.setup_url(), manifest.bytes, &mut file, cancel)?;
            file.flush()?;
            file.sync_all()?;
        }
        let size = fs::metadata(&partial)?.len();
        if size != manifest.bytes {
            let _ = fs::remove_file(&partial);
            return Err(io::Error::other("The downloaded update has the wrong size."));
        }
        if sha256_file(&partial)? != manifest.sha256 {
            let _ = fs::remove_file(&partial);
            return Err(io::Error::other("The downloaded update failed its SHA-256 check."));
        }
        fs::rename(&partial, &target)?;
        fs::write(target.with_extension("sha256"), &manifest.sha256)?;
        Ok(Cached {
            version: manifest.version,
            phase: UpdatePhase::Ready,
            setup: target,
        })
    }
}

fn sha256_file(path: &Path) -> io::Result<String> {
    let digest = super::crypto::sha256(File::open(path)?.take(MAX_SETUP_BYTES + 1))?;
    Ok(digest.iter().map(|byte| format!("{byte:02x}")).collect())
}

fn latest(installed: ReleaseVersion, cancel: &Cancellation) -> io::Result<Option<Manifest>> {
    let mut bytes = Vec::new();
    let url = format!("{REPOSITORY}/releases/latest/download/{MANIFEST}");
    if let Err(error) = super::http::get(&url, 4096, &mut bytes, cancel) {
        return if error.kind() == io::ErrorKind::NotFound {
            Ok(None)
        } else {
            Err(error)
        };
    }
    let manifest = Manifest::parse(&String::from_utf8_lossy(&bytes))
        .ok_or_else(|| io::Error::other("The update information on GitHub is not valid."))?;
    Ok((manifest.version > installed).then_some(manifest))
}

fn launch_setup(setup: &Path) -> io::Result<()> {
    use std::os::windows::process::CommandExt;
    const DETACHED_PROCESS: u32 = 0x0000_0008;
    const CREATE_NEW_PROCESS_GROUP: u32 = 0x0000_0200;
    std::process::Command::new(setup)
        .args([
            "/VERYSILENT",
            "/SUPPRESSMSGBOXES",
            "/NORESTART",
            "/CLOSEAPPLICATIONS",
            "/RELAUNCH",
        ])
        .creation_flags(DETACHED_PROCESS | CREATE_NEW_PROCESS_GROUP)
        .spawn()
        .map(|_| ())
}

fn run(
    store: Store,
    installed: ReleaseVersion,
    requests: mpsc::Receiver<Request>,
    cancel: Cancellation,
    notify: &impl Fn(UpdateEvent),
) {
    let mut cached = store.load(installed);
    match &cached {
        Some(update) => notify(UpdateEvent::Ready {
            version: update.version,
            phase: update.phase,
            startup: true,
        }),
        None => notify(UpdateEvent::StartupComplete),
    }
    let mut prepared: Option<u64> = None;
    while let Ok(request) = requests.recv() {
        if matches!(request, Request::Stop) {
            break;
        }
        if cancel.is_cancelled() && !matches!(request, Request::Defer) {
            continue;
        }
        let mut operation = None;
        let result: io::Result<()> = (|| {
            match request {
                Request::Stop => {}
                Request::Check(_manual) => {
                    if let Some(update) = &cached {
                        notify(UpdateEvent::Ready {
                            version: update.version,
                            phase: update.phase,
                            startup: false,
                        });
                    } else if let Some(manifest) = latest(installed, &cancel)? {
                        let update = store.download(&manifest, &cancel)?;
                        notify(UpdateEvent::Ready {
                            version: update.version,
                            phase: update.phase,
                            startup: false,
                        });
                        cached = Some(update);
                    } else {
                        notify(UpdateEvent::Current);
                    }
                }
                Request::Defer => {
                    let update = cached
                        .as_mut()
                        .ok_or_else(|| io::Error::other("Check for updates again."))?;
                    fs::write(store.marker(), update.version.to_string())?;
                    update.phase = UpdatePhase::NextLaunch;
                    notify(UpdateEvent::Deferred);
                }
                Request::Prepare(token, operation_cancel) => {
                    operation = Some(token);
                    if operation_cancel.is_cancelled() {
                        notify(UpdateEvent::Cancelled(token));
                        return Ok(());
                    }
                    let update = cached
                        .as_ref()
                        .ok_or_else(|| io::Error::other("Check for updates again."))?;
                    if !update.setup.is_file() {
                        cached = None;
                        return Err(io::Error::other("The downloaded update is missing. Check for updates again."));
                    }
                    prepared = Some(token);
                    notify(UpdateEvent::HandoffReady(token));
                }
                Request::Commit(token) => {
                    operation = Some(token);
                    if prepared == Some(token)
                        && let Some(update) = &cached
                    {
                        let _ = fs::remove_file(store.marker());
                        launch_setup(&update.setup)?;
                        prepared = None;
                        notify(UpdateEvent::Committed(token));
                    }
                }
                Request::Cancel(token) => {
                    operation = Some(token);
                    if prepared == Some(token) {
                        prepared = None;
                    }
                    notify(UpdateEvent::Cancelled(token));
                }
            }
            Ok(())
        })();
        if let Err(error) = result {
            notify(UpdateEvent::Error {
                message: error.into(),
                startup: false,
                operation,
            });
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn manifest_parses_strictly() {
        let text = "peek-update-v1\nversion=1.2.3\nbytes=42\nsha256=".to_owned() + &"a".repeat(64);
        let manifest = Manifest::parse(&text).expect("valid manifest");
        assert_eq!(manifest.version, ReleaseVersion(1, 2, 3));
        assert_eq!(manifest.bytes, 42);
        assert_eq!(
            manifest.setup_url(),
            "https://github.com/minhhoang140800/Peek/releases/download/v1.2.3/Peek-Setup.exe"
        );
        assert!(Manifest::parse("peek-update-v2\nversion=1.2.3").is_none());
        assert!(Manifest::parse("peek-update-v1\nversion=1.2.3\nbytes=0\nsha256=00").is_none());
    }
}
