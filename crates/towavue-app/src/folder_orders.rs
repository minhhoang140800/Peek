//! Peek: remembers the media order chosen in each folder.
//!
//! Choosing an order while a folder is open saves it for that folder and as the
//! app-wide default. Opening a folder with a saved order applies it; other
//! folders use the app-wide default. Stored in `%APPDATA%\Peek\folder-orders.conf`
//! as `code<TAB>path` lines; unreadable lines are ignored.
use std::collections::HashMap;
use std::path::{Path, PathBuf};
use towavue_core::ListingOrder;

const MAX_ENTRIES: usize = 5000;
const HEADER: &str = "# Peek folder orders v1";

#[derive(Default)]
pub(crate) struct FolderOrders {
    file: Option<PathBuf>,
    entries: HashMap<String, (u16, PathBuf)>,
}

fn key(folder: &Path) -> String {
    folder
        .to_string_lossy()
        .trim_end_matches(['\\', '/'])
        .to_lowercase()
}

impl FolderOrders {
    pub(crate) fn load() -> Self {
        let file = crate::configuration::path(std::env::var_os("APPDATA"), "folder-orders.conf").ok();
        let mut entries = HashMap::new();
        if let Some(text) = file.as_ref().and_then(|file| std::fs::read_to_string(file).ok()) {
            for line in text.lines().filter(|line| !line.starts_with('#')) {
                let Some((code, folder)) = line.split_once('\t') else {
                    continue;
                };
                let Ok(code) = code.trim().parse::<u16>() else {
                    continue;
                };
                if ListingOrder::decode(code, false).is_some() && !folder.is_empty() {
                    let folder = PathBuf::from(folder);
                    entries.insert(key(&folder), (code, folder));
                }
            }
        }
        Self { file, entries }
    }

    pub(crate) fn get(&self, folder: &Path) -> Option<ListingOrder> {
        let (code, _) = self.entries.get(&key(folder))?;
        ListingOrder::decode(*code, false)
    }

    pub(crate) fn set(&mut self, folder: &Path, order: ListingOrder) {
        let code = order.encode();
        if self.entries.get(&key(folder)).is_some_and(|(old, _)| *old == code) {
            return;
        }
        if self.entries.len() >= MAX_ENTRIES && !self.entries.contains_key(&key(folder)) {
            return;
        }
        self.entries.insert(key(folder), (code, folder.to_owned()));
        self.save();
    }

    fn save(&self) {
        let Some(file) = &self.file else { return };
        let mut text = String::from(HEADER);
        text.push('\n');
        let mut rows: Vec<_> = self.entries.values().collect();
        rows.sort_by(|left, right| left.1.cmp(&right.1));
        for (code, folder) in rows {
            text.push_str(&format!("{code}\t{}\n", folder.display()));
        }
        if let Some(parent) = file.parent() {
            let _ = std::fs::create_dir_all(parent);
        }
        let temporary = file.with_extension("conf.tmp");
        if std::fs::write(&temporary, text).is_ok() {
            let _ = std::fs::rename(&temporary, file);
        }
    }
}
