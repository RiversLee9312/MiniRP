//! PAX transfer only. File bytes and metadata are stored in LayerFS objects,
//! never in a tar blob or in an extracted host directory.
use crate::{fail, tree::{self, Entry, LinuxMetadata, Tree}, Result};
use layerfs_content::{
    construct_stream,
    FileView,
    filesystem::{name::symlink::SymlinkTarget, tree::attribute::PortableMetadata},
    object::inode_leaf::InodeKind,
    AuthenticatedObjects, ObjectId,
};
use layerfs_history::HistoryCatalog;
use layerfs_storage::Storage;
use layerfs_telemetry::timer::Timing;
use std::{
    collections::{BTreeMap, BTreeSet},
    fs::{File, OpenOptions},
    io::{self, Read},
    path::Path,
};

fn timestamp(text: &str) -> Result<(i64, u32)> {
    let negative = text.starts_with('-');
    let unsigned = text.trim_start_matches('-');
    let (seconds, fraction) = unsigned.split_once('.').unwrap_or((unsigned, ""));
    if fraction.len() > 9 || seconds.is_empty() || !seconds.bytes().chain(fraction.bytes()).all(|b| b.is_ascii_digit()) {
        return Err(fail("invalid PAX timestamp"));
    }
    let mut seconds: i64 = seconds.parse()?;
    let nanos = if fraction.is_empty() { 0 } else {
        fraction.parse::<u32>()? * 10_u32.pow((9-fraction.len()) as u32)
    };
    if negative {
        seconds = -seconds;
        if nanos != 0 { return Ok((seconds.checked_sub(1).ok_or_else(|| fail("timestamp overflow"))?, 1_000_000_000-nanos)); }
    }
    Ok((seconds, nanos))
}

fn time_text(seconds: i64, nanos: u32) -> String {
    if nanos == 0 { seconds.to_string() }
    else if seconds >= 0 { format!("{seconds}.{nanos:09}") }
    else { format!("-{}.{:09}", -(seconds+1), 1_000_000_000-nanos) }
}

type Pax = BTreeMap<String, Vec<u8>>;
fn value<'a>(pax: &'a Pax, key: &str) -> Result<Option<&'a str>> {
    pax.get(key).map(|bytes| std::str::from_utf8(bytes).map_err(Into::into)).transpose()
}

fn sparse(pax: &Pax, size: u64) -> Result<Option<(u64, Vec<(u64,u64)>)>> {
    let Some(map) = value(pax, "GNU.sparse.map")? else {
        if pax.keys().any(|k| k.starts_with("GNU.sparse.")) {
            return Err(fail("unsupported GNU sparse PAX version; use 0.1"));
        }
        return Ok(None);
    };
    let logical: u64 = value(pax, "GNU.sparse.size")?.ok_or_else(|| fail("missing sparse size"))?.parse()?;
    let count: usize = value(pax, "GNU.sparse.numblocks")?.ok_or_else(|| fail("missing sparse extent count"))?.parse()?;
    let fields: Vec<u64> = map.split(',').map(str::parse).collect::<std::result::Result<_,_>>()?;
    if fields.len() % 2 != 0 || fields.len()/2 != count { return Err(fail("invalid sparse map")); }
    let mut extents = Vec::new();
    let mut end = 0;
    let mut bytes = 0_u64;
    for pair in fields.chunks_exact(2) {
        let next = pair[0].checked_add(pair[1]).ok_or_else(|| fail("sparse extent overflow"))?;
        if pair[0] < end || next > logical { return Err(fail("invalid sparse extent")); }
        end = next;
        bytes = bytes.checked_add(pair[1]).ok_or_else(|| fail("sparse extent overflow"))?;
        extents.push((pair[0],pair[1]));
    }
    if bytes != size { return Err(fail("sparse body size mismatch")); }
    Ok(Some((logical, extents)))
}

struct SparseReader<R> {
    source: R,
    pos: u64,
    logical: u64,
    index: usize,
    extents: Vec<(u64,u64)>,
}
impl<R: Read> Read for SparseReader<R> {
    fn read(&mut self, buffer: &mut [u8]) -> io::Result<usize> {
        if buffer.is_empty() || self.pos == self.logical { return Ok(0); }
        while self.index < self.extents.len() && self.pos >= self.extents[self.index].0 + self.extents[self.index].1 {
            self.index += 1;
        }
        let extent = self.extents.get(self.index);
        let count = match extent {
            Some(&(offset,len)) if self.pos >= offset => {
                let count = buffer.len().min((offset+len-self.pos).try_into().unwrap_or(usize::MAX));
                self.source.read_exact(&mut buffer[..count])?;
                count
            },
            _ => {
                let end = extent.map(|(offset,_)| *offset).unwrap_or(self.logical);
                let count = buffer.len().min((end-self.pos).try_into().unwrap_or(usize::MAX));
                buffer[..count].fill(0);
                count
            }
        };
        self.pos += count as u64;
        Ok(count)
    }
}

pub struct Imported {
    pub tree: Tree,
    pub links: BTreeMap<String,String>,
    pub files_read: u64,
    pub bytes_read: u64,
}

pub fn import(storage: &Storage, archive: &Path, old: &Tree, partial: bool, removed: &[String]) -> Result<Imported> {
    let mut tree = if partial { old.clone() } else { Tree::new() };
    for name in removed {
        let name = tree::path(name)?;
        if name.is_empty() || !partial { return Err(fail("invalid partial removal")); }
        tree.retain(|path,_| path != &name && !path.strip_prefix(&name).is_some_and(|s| s.starts_with('/')));
    }
    let mut source = tar::Archive::new(File::open(archive)?);
    let mut seen = BTreeSet::new();
    let mut used = BTreeSet::new();
    let mut links = BTreeMap::new();
    let mut files_read = 0;
    let mut bytes_read = 0;
    for item in source.entries()? {
        let mut item = item?;
        let mut pax = Pax::new();
        if let Some(extensions) = item.pax_extensions()? {
            for extension in extensions {
                let extension = extension?;
                let key = std::str::from_utf8(extension.key_bytes())?.to_owned();
                if pax.insert(key, extension.value_bytes().to_vec()).is_some() {
                    return Err(fail("duplicate PAX field"));
                }
            }
        }
        let raw = item.path_bytes();
        let name = tree::path(value(&pax,"GNU.sparse.name")?.unwrap_or(std::str::from_utf8(&raw)?))?;
        if !seen.insert(name.clone()) { return Err(fail("duplicate archive entry")); }
        if seen.len() > 1_000_000 { return Err(fail("workspace entry limit")); }
        for key in pax.keys() {
            if !matches!(key.as_str(), "path"|"linkpath"|"size"|"uid"|"gid"|"uname"|"gname"|"mtime"|"atime"|"ctime"|
                "GNU.sparse.name"|"GNU.sparse.map"|"GNU.sparse.size"|"GNU.sparse.numblocks")
                && !key.starts_with("SCHILY.xattr.user.") {
                return Err(fail("unsupported PAX field"));
            }
        }
        let header = item.header();
        let kind = header.entry_type();
        if kind.is_hard_link() {
            let target = item.link_name_bytes().ok_or_else(|| fail("missing hardlink target"))?;
            let target = tree::path(std::str::from_utf8(&target)?)?;
            if target == name { return Err(fail("self hardlink")); }
            links.insert(name.clone(),target);
            tree.remove(&name);
            continue;
        }
        let kind = if kind.is_file() { InodeKind::RegularFile }
        else if kind.is_dir() { InodeKind::Directory }
        else if kind.is_symlink() { InodeKind::Symlink }
        else { return Err(fail("unsupported archive inode type")); };
        let (secs,nanos) = match value(&pax,"mtime")? {
            Some(time) => timestamp(time)?,
            None => (i64::try_from(header.mtime()?)?,0),
        };
        let portable = PortableMetadata { mode: header.mode()?, mtime_seconds: secs, mtime_nanoseconds: nanos };
        portable.validate(kind)?;
        let mut linux = LinuxMetadata {
            uid: header.uid()?,
            gid: header.gid()?,
            atime: value(&pax,"atime")?.map(str::to_owned),
            ..Default::default()
        };
        if let Some(uid) = value(&pax,"uid")? { linux.uid = uid.parse()?; }
        if let Some(gid) = value(&pax,"gid")? { linux.gid = gid.parse()?; }
        if let Some(atime) = &linux.atime { timestamp(atime)?; }
        for (key,bytes) in &pax {
            if let Some(name) = key.strip_prefix("SCHILY.xattr.") {
                linux.xattrs.insert(name.to_owned(),bytes.clone());
            }
        }
        let content = match kind {
            InodeKind::Directory => {
                if item.size() != 0 { return Err(fail("directory has body")); }
                None
            },
            InodeKind::Symlink => {
                let target = item.link_name_bytes().ok_or_else(|| fail("missing symlink target"))?;
                Some(tree::symlink(storage,&target)?)
            },
            InodeKind::RegularFile => {
                let size = item.size();
                let sparse = sparse(&pax,size)?;
                let expected = sparse.as_ref().map(|(size,_)| *size).unwrap_or(size);
                let save = storage.begin_save()?;
                let built = {
                    let mut sink = save.sink();
                    let policy = storage.policy().construction();
                    Timing::disabled("minirp.import-file", |timer| {
                        if let Some((logical,extents)) = sparse {
                            linux.sparse = Some(extents.clone());
                            let reader = SparseReader { source: &mut item, pos:0, logical, index:0, extents };
                            construct_stream(policy,&policy.capacities(),reader,&mut sink,timer.child("content"))
                        } else {
                            construct_stream(policy,&policy.capacities(),&mut item,&mut sink,timer.child("content"))
                        }
                    }).0?
                };
                if built.logical_len != expected { return Err(fail("archive body length mismatch")); }
                save.finish()?;
                files_read += 1;
                bytes_read += size;
                Some(built.root)
            }
        };
        linux.validate()?;
        // Any prior same-type inode can be reused while ensuring distinct
        // primary entries do not accidentally acquire one serial. In a
        // partial update the caller must supply all surviving link aliases of
        // a modified group.
        let serial = old.get(&name).filter(|entry| entry.kind == kind)
            .filter(|entry| used.insert(entry.serial)).map(|entry|entry.serial).unwrap_or(0);
        if let Some(previous) = tree.get(&name) {
            if previous.kind == InodeKind::Directory && kind != InodeKind::Directory {
                tree.retain(|path,_| !path.strip_prefix(&name).is_some_and(|s| s.starts_with('/')));
            }
        }
        tree.insert(name, Entry { serial, kind, portable, linux, content });
    }
    Ok(Imported { tree, links, files_read, bytes_read })
}

pub fn resolve_links(imported: &mut Imported, catalog: &dyn HistoryCatalog, scope: layerfs_content::filesystem::InodeScope) -> Result<()> {
    tree::allocate(&mut imported.tree,catalog,scope)?;
    // GNU tar writes a primary entry before its aliases. Resolve chains as well
    // and refuse cycles or a target outside the snapshot.
    let mut remaining = std::mem::take(&mut imported.links);
    while !remaining.is_empty() {
        let ready: Vec<_> = remaining.iter().filter_map(|(name,target)| imported.tree.get(target).map(|entry|(name.clone(),entry.clone()))).collect();
        if ready.is_empty() { return Err(fail("missing or cyclic hardlink target")); }
        for (name,entry) in ready {
            if entry.kind == InodeKind::Directory { return Err(fail("directory hardlink")); }
            remaining.remove(&name);
            imported.tree.insert(name,entry);
        }
    }
    tree::validate(&imported.tree)
}

/// One bounded authenticated read window for tar's sequential writer.
struct ContentReader<'a> {
    reader: &'a dyn AuthenticatedObjects,
    view: FileView,
    extents: Vec<(u64,u64)>,
    index: usize,
    pos: u64,
}
impl Read for ContentReader<'_> {
    fn read(&mut self, output: &mut [u8]) -> io::Result<usize> {
        if output.is_empty() { return Ok(0); }
        while let Some(&(start,len)) = self.extents.get(self.index) {
            let end = start+len;
            self.pos = self.pos.max(start);
            if self.pos == end { self.index += 1; continue; }
            let count = output.len().min(1024*1024).min((end-self.pos).try_into().unwrap_or(usize::MAX));
            let mut target = &mut output[..count];
            Timing::disabled("minirp.export-file", |scope| self.view.read_range(self.reader,self.pos..self.pos+count as u64,&mut target,scope)).0
                .map_err(io::Error::other)?;
            self.pos += count as u64;
            return Ok(count);
        }
        Ok(0)
    }
}

/// A diff includes the entire changed hardlink group. This prevents an alias
/// from depending on a primary entry absent from the transfer.
pub fn changed(before: &Tree, after: &Tree) -> (BTreeSet<String>,Vec<String>) {
    let mut changed = BTreeSet::new();
    let mut groups = BTreeSet::new();
    let mut removed = Vec::new();
    for (path, entry) in after {
        if before.get(path) != Some(entry) { changed.insert(path.clone()); groups.insert(entry.serial); }
    }
    for (path, entry) in before {
        if !after.contains_key(path) { removed.push(path.clone()); groups.insert(entry.serial); }
    }
    for (path, entry) in after {
        if groups.contains(&entry.serial) { changed.insert(path.clone()); }
    }
    (changed,removed)
}

pub fn export(reader: &dyn AuthenticatedObjects, tree: &Tree, output: &Path, selected: Option<&BTreeSet<String>>) -> Result<(u64,u64)> {
    let file = OpenOptions::new().write(true).create_new(true).open(output)?;
    let mut archive = tar::Builder::new(file);
    let mut seen = BTreeMap::<u64,String>::new();
    let mut files = 0;
    let mut bytes = 0;
    for (path,entry) in tree {
        if selected.is_some_and(|paths| !paths.contains(path)) { continue; }
        let name = if path.is_empty() { ".".to_owned() } else { format!("./{path}") };
        let mut header = tar::Header::new_ustar();
        header.set_mode(entry.portable.mode);
        header.set_uid(entry.linux.uid);
        header.set_gid(entry.linux.gid);
        header.set_mtime(entry.portable.mtime_seconds.max(0) as u64);
        let mut pax = Pax::new();
        pax.insert("mtime".into(),time_text(entry.portable.mtime_seconds,entry.portable.mtime_nanoseconds).into_bytes());
        if let Some(time) = &entry.linux.atime { pax.insert("atime".into(),time.as_bytes().to_vec()); }
        if entry.kind != InodeKind::Directory {
            if let Some(target) = seen.get(&entry.serial) {
                header.set_entry_type(tar::EntryType::Link);
                header.set_size(0);
                append_pax(&mut archive,&pax)?;
                archive.append_link(&mut header,name,target)?;
                continue;
            }
            seen.insert(entry.serial,name.clone());
        }
        for (key,val) in &entry.linux.xattrs { pax.insert(format!("SCHILY.xattr.{key}"),val.clone()); }
        match entry.kind {
            InodeKind::Directory => {
                header.set_entry_type(tar::EntryType::Directory);
                header.set_size(0);
                append_pax(&mut archive,&pax)?;
                archive.append_data(&mut header,name,io::empty())?;
            },
            InodeKind::Symlink => {
                header.set_entry_type(tar::EntryType::Symlink);
                header.set_size(0);
                let root = entry.content.ok_or_else(|| fail("missing symlink object"))?;
                let target = SymlinkTarget::decode(&reader.read_canonical(root)?)?;
                let target = std::str::from_utf8(target.as_bytes())?;
                append_pax(&mut archive,&pax)?;
                archive.append_link(&mut header,name,target)?;
            },
            InodeKind::RegularFile => {
                let root: ObjectId = entry.content.ok_or_else(|| fail("missing content root"))?;
                let view = Timing::disabled("minirp.export-open", |scope| FileView::open(reader,root,scope.child("file"))).0?;
                let logical = view.logical_len();
                let extents = entry.linux.sparse.clone().unwrap_or_else(|| vec![(0,logical)]);
                let stored: u64 = extents.iter().map(|(_,len)| *len).sum();
                if entry.linux.sparse.is_some() {
                    pax.insert("GNU.sparse.size".into(),logical.to_string().into_bytes());
                    pax.insert("GNU.sparse.numblocks".into(),extents.len().to_string().into_bytes());
                    pax.insert("GNU.sparse.name".into(),name.as_bytes().to_vec());
                    pax.insert("GNU.sparse.map".into(),extents.iter().flat_map(|(at,len)|[at.to_string(),len.to_string()]).collect::<Vec<_>>().join(",").into_bytes());
                }
                header.set_entry_type(tar::EntryType::Regular);
                header.set_size(stored);
                append_pax(&mut archive,&pax)?;
                // GNU's PAX sparse 0.1 format uses a synthetic physical
                // member name and the actual name from GNU.sparse.name.
                let physical = if entry.linux.sparse.is_some() { "GNUSparseFile/minirp".to_owned() } else { name };
                archive.append_data(&mut header,physical,ContentReader{reader,view,extents,index:0,pos:0})?;
                files += 1;
                bytes += stored;
            }
        }
    }
    archive.finish()?;
    archive.into_inner()?.sync_all()?;
    Ok((files,bytes))
}

fn append_pax<W: io::Write>(archive: &mut tar::Builder<W>, pax: &Pax) -> Result<()> {
    // GNU tar's sparse 0.1 reader consumes the size and extent count before
    // its extent vector. Lexical order would put the map before its count.
    let sparse = ["GNU.sparse.size","GNU.sparse.numblocks","GNU.sparse.name","GNU.sparse.map"];
    let first = sparse.into_iter().filter_map(|key| pax.get(key).map(|value|(key,value.as_slice())));
    let rest = pax.iter().filter(|(key,_)| !key.starts_with("GNU.sparse.")).map(|(key,value)|(key.as_str(),value.as_slice()));
    archive.append_pax_extensions(first.chain(rest))?;
    Ok(())
}

