"""Apply the narrowly scoped private-local-Store port to the pinned release.

The canonical content grammar, history catalog, SQLite schema, publication,
packing and GC algorithms remain upstream. Android uses the existing POSIX
directory flock, inode fence, SQLite WAL and statvfs margin.
"""
import pathlib
import sys


def replace(path, old, new):
    content = path.read_text(encoding="utf-8")
    if new in content:
        return
    if old not in content:
        raise SystemExit(f"Unexpected LayerFS source: {path.name}")
    path.write_text(content.replace(old, new), encoding="utf-8", newline="\n")


upstream = pathlib.Path(sys.argv[1]).resolve()
persistence = upstream / "engine/crates/layerfs-persistence"
for name in (
    "Cargo.toml",
    "src/lib.rs",
    "src/backend/sqlite/lifecycle/mod.rs",
    "src/backend/sqlite/objects/provider.rs",
    "src/history/graph/fused.rs",
    "src/backend/sqlite/session/connection.rs",
    "src/config/sqlite.rs",
    "src/backend/sqlite/lane/writer_admission.rs",
):
    path = persistence / name
    # Cargo's single-quoted cfg keys and Rust cfg macros share this spelling.
    content = path.read_text(encoding="utf-8")
    for old in ('any(target_os = "linux", target_os = "macos")',
                'any(target_os = "macos", target_os = "linux")'):
        content = content.replace(old, old[:-1] + ', target_os = "android")')
    path.write_text(content, encoding="utf-8", newline="\n")

# Windows uses a separate lock-file handle in the Store directory. It must
# never lock the SQLite database, WAL, or SHM handle. File::lock/try_lock use
# the native Windows locking API and release automatically on process exit.
windows_dep = '''
[target.'cfg(windows)'.dependencies]
rusqlite = { version = "=0.40.2", features = ["bundled"] }
windows-sys = { version = "=0.61.2", features = ["Win32_Foundation", "Win32_Storage_FileSystem"] }
'''
manifest = persistence / "Cargo.toml"
content = manifest.read_text(encoding="utf-8")
if windows_dep not in content:
    manifest.write_text(content + windows_dep, encoding="utf-8", newline="\n")

for name in ("src/backend/sqlite/session/connection.rs", "src/config/sqlite.rs",
             "src/lib.rs", "src/backend/sqlite/lifecycle/mod.rs",
             "src/backend/sqlite/objects/provider.rs", "src/history/graph/fused.rs"):
    path = persistence / name
    content = path.read_text(encoding="utf-8")
    for old in ('any(target_os = "linux", target_os = "macos", target_os = "android")',
                'any(target_os = "macos", target_os = "linux", target_os = "android")'):
        content = content.replace(old, old[:-1] + ', windows)')
    path.write_text(content, encoding="utf-8", newline="\n")

writer = persistence / "src/backend/sqlite/lane/writer_admission.rs"
content = writer.read_text(encoding="utf-8")
if "fn windows_lane(" not in content:
    content = content.replace(
        "pub(crate) struct Writer {",
        '''#[cfg(windows)]
fn windows_lane(path: &Path) -> Result<std::fs::File, BackendError> {
    use std::os::windows::fs::OpenOptionsExt;
    let directory = path.parent().ok_or(BackendError::Integrity)?;
    let path = directory.join(".layerfs-writer.lock");
    // OPEN_REPARSE_POINT prevents following a malicious replacement.
    let file = std::fs::OpenOptions::new().read(true).write(true).create(true)
        .truncate(false).custom_flags(0x00200000).open(path)
        .map_err(|_| BackendError::Integrity)?;
    use std::os::windows::fs::MetadataExt;
    let metadata = file.metadata().map_err(|_| BackendError::Integrity)?;
    if !metadata.is_file() || metadata.file_attributes() & 0x400 != 0 {
        return Err(BackendError::Integrity);
    }
    Ok(file)
}

pub(crate) struct Writer {
    #[cfg(windows)]
    lock: std::fs::File,''')
    unsupported = '#[cfg(not(any(target_os = "linux", target_os = "macos", target_os = "android")))]'
    positions = [
        '''#[cfg(windows)]
        {
            let file = windows_lane(path)?;
            file.lock().map_err(|_| BackendError::Integrity)?;
            Ok(Self { lock: file })
        }
        ''',
        '''#[cfg(windows)]
        {
            let file = windows_lane(path)?;
            match file.try_lock() {
                Ok(()) => Ok(Some(Self { lock: file })),
                Err(std::fs::TryLockError::WouldBlock) => Ok(None),
                Err(std::fs::TryLockError::Error(_)) => Err(BackendError::Integrity),
            }
        }
        ''',
        '''#[cfg(windows)]
        {
            match self.lock.unlock() {
                Ok(()) => Ok(()),
                Err(_) => Err(self),
            }
        }
        ''',
    ]
    if content.count(unsupported) != len(positions):
        raise SystemExit("Unexpected LayerFS writer lock implementation")
    parts = content.split(unsupported)
    content = parts[0]
    for addition, tail in zip(positions, parts[1:]):
        content += addition + '#[cfg(not(any(target_os = "linux", target_os = "macos", target_os = "android", windows)))]' + tail
    writer.write_text(content, encoding="utf-8", newline="\n")

identity = persistence / "src/backend/sqlite/lifecycle/identity.rs"
replace(identity, "    pub(crate) fn capture(path: &Path)", 
        '    #[cfg_attr(windows, allow(unsafe_code))]\n    pub(crate) fn capture(path: &Path)')
replace(identity, '''        #[cfg(not(unix))]
        {
            let _ = metadata;
            Ok(None)
        }''', '''        #[cfg(windows)]
        {
            use std::os::windows::{fs::OpenOptionsExt, io::AsRawHandle};
            use windows_sys::Win32::Storage::FileSystem::{
                GetFileInformationByHandle, BY_HANDLE_FILE_INFORMATION,
                FILE_SHARE_READ, FILE_SHARE_WRITE, FILE_SHARE_DELETE,
                FILE_FLAG_OPEN_REPARSE_POINT, FILE_ATTRIBUTE_REPARSE_POINT,
            };
            let _ = metadata;
            let file = std::fs::OpenOptions::new().read(true)
                .share_mode(FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE)
                .custom_flags(FILE_FLAG_OPEN_REPARSE_POINT).open(path)?;
            let mut info: BY_HANDLE_FILE_INFORMATION = unsafe { std::mem::zeroed() };
            if unsafe { GetFileInformationByHandle(file.as_raw_handle() as _, &mut info) } == 0 {
                return Err(std::io::Error::last_os_error());
            }
            if info.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT != 0 || info.nNumberOfLinks != 1 {
                return Err(std::io::Error::other("Store file identity/link mismatch"));
            }
            Ok(Some(Self { dev: info.dwVolumeSerialNumber as u64,
                ino: (u64::from(info.nFileIndexHigh) << 32) | u64::from(info.nFileIndexLow) }))
        }
        #[cfg(not(any(unix, windows)))]
        {
            let _ = metadata;
            Ok(None)
        }''')

headroom = persistence / "src/backend/sqlite/lifecycle/headroom.rs"
replace(headroom, "pub(crate) fn admit(path: &Path, bytes: u64)", 
        '#[cfg_attr(windows, allow(unsafe_code))]\npub(crate) fn admit(path: &Path, bytes: u64)')
replace(headroom, '''    let filesystem = nix::sys::statvfs::statvfs(path).map_err(|_| BackendError::Integrity)?;
    let available =
        u128::from(filesystem.blocks_available()) * u128::from(filesystem.fragment_size());''',
        '''    #[cfg(unix)]
    let available = {
        let filesystem = nix::sys::statvfs::statvfs(path).map_err(|_| BackendError::Integrity)?;
        u128::from(filesystem.blocks_available()) * u128::from(filesystem.fragment_size())
    };
    #[cfg(windows)]
    let available = {
        use std::os::windows::ffi::OsStrExt;
        use windows_sys::Win32::Storage::FileSystem::GetDiskFreeSpaceExW;
        let directory = path.parent().ok_or(BackendError::Integrity)?;
        let name: Vec<u16> = directory.as_os_str().encode_wide().chain(Some(0)).collect();
        let mut bytes = 0u64;
        if unsafe { GetDiskFreeSpaceExW(name.as_ptr(), &mut bytes, std::ptr::null_mut(), std::ptr::null_mut()) } == 0 {
            return Err(BackendError::Integrity);
        }
        u128::from(bytes)
    };''')

verify = persistence / "src/backend/sqlite/compact/verify.rs"
replace(verify, "pub(crate) fn open_immutable(path: &Path) -> HistoryResult<Connection> {",
        '''#[cfg(windows)]
pub(crate) fn immutable_uri(path: &Path) -> String {
    // Windows compaction is still disabled. Its shared readers nevertheless
    // compile here: encode a local absolute DOS path without letting reserved
    // URI delimiters change the SQLite filename.
    use std::fmt::Write;
    let Some(value) = path.to_str() else { return "file:/invalid?immutable=1".to_owned(); };
    let value = value.strip_prefix(r"\\\\?\\").unwrap_or(value).replace('\\\\', "/");
    let mut uri = String::from("file:///");
    for byte in value.bytes() {
        match byte {
            b'a'..=b'z' | b'A'..=b'Z' | b'0'..=b'9' | b'-' | b'_' | b'.' | b'~' | b'/' | b':' => uri.push(char::from(byte)),
            _ => { let _ = write!(uri, "%{byte:02X}"); }
        }
    }
    uri.push_str("?immutable=1");
    uri
}

pub(crate) fn open_immutable(path: &Path) -> HistoryResult<Connection> {''')

# Scoped backup replay preserves the original recorded Commit time. The
# existing Commit constructor and conditional publication still decide IDs,
# parent/base, metadata, authority and all accounting. Only the authorized
# import adapter supplies the historical clock; normal calls use None.
commit = persistence / "src/history/graph/commit.rs"
replace(commit, '''pub(crate) fn commit_branch(
    tx: &Transaction<'_>,
    request: &CommitRequest,
) -> HistoryResult<CommitOutcome> {''', '''pub(crate) fn commit_branch(
    tx: &Transaction<'_>,
    request: &CommitRequest,
) -> HistoryResult<CommitOutcome> {
    commit_branch_at(tx, request, None)
}

pub(crate) fn commit_branch_at(
    tx: &Transaction<'_>,
    request: &CommitRequest,
    imported_time_ms: Option<i64>,
) -> HistoryResult<CommitOutcome> {''')
replace(commit, '''            ..request.meta.clone()
        },
        None,
    )?;''', '''            ..request.meta.clone()
        },
        imported_time_ms,
    )?;''')
catalog = persistence / "src/history/catalog.rs"
content = catalog.read_text(encoding="utf-8")
extension = '''
impl HistoryProvider {
    /// Replay an authenticated historical Commit into a scoped SQLite Store
    /// using the original clock. All normal conditional Commit checks apply.
    pub fn import_commit_at(
        &self,
        request: &CommitRequest,
        time_ms: i64,
    ) -> HistoryResult<CommitOutcome> {
        if !matches!(&self.engine, crate::backend::Engine::Sqlite(_)) {
            return Err(HistoryError::Unsupported("scoped historical Commit import"));
        }
        self.write(|tx| commit::commit_branch_at(tx, request, Some(time_ms)))
    }
}
'''
if extension not in content:
    catalog.write_text(content + extension, encoding="utf-8", newline="\n")

# Keep the normal Linux/macOS upstream checks intact. The bridge itself
# validates a local owner-only directory and filesystem before Store creation
# or open; Android uses the same kernel locking and disk-space guard.
