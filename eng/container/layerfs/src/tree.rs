//! Portable workspace namespace backed by LayerFS's canonical constructors.
use crate::{fail, Result};
use layerfs_content::{
    compare::{list_directory, TreeTable},
    filesystem::{
        name::symlink::{emit_symlink, SymlinkTarget},
        root::{profile_id, FilesystemRoot, FilesystemRootId},
        tree::{
            attribute::{
                build_attribute_tree, emit_value, read_opaque, read_portable, AttributeEntry,
                AttributeKey, AttributeReadWork, PortableMetadata,
            },
            directory::update::{apply_bindings, build_directory,empty_directory,DirectoryRootHandle},
            inode::update::{apply_inode_values,build_table},
            pages::page::MAXIMUM_SCRATCH_BYTES,
        },
        FilesystemObjects, InodeScope, LogicalPath, PathName,
    },
    object::inode_leaf::{InodeKind, InodeMetadata, InodeValue},
    AuthenticatedObjects, FinalizedObject, ObjectId, ObjectRole,
};
use layerfs_history::{BindingHint, HistoryCatalog, ReserveRequest};
use layerfs_storage::Storage;
use serde::{Deserialize, Serialize};
use std::collections::{BTreeMap, BTreeSet};

const METADATA_DOMAIN: &str = "minirp.linux";
const METADATA_LIMIT: usize = 1024 * 1024;
const ATTRIBUTE_BYTES: usize = 32 * 1024;
const MAX_ENTRIES: usize = 1_000_000;

#[derive(Clone, Debug, Eq, PartialEq, Serialize, Deserialize, Default)]
pub struct LinuxMetadata {
    pub uid: u64,
    pub gid: u64,
    pub atime: Option<String>,
    pub xattrs: BTreeMap<String, Vec<u8>>,
    pub sparse: Option<Vec<(u64, u64)>>,
}

impl LinuxMetadata {
    pub fn validate(&self) -> Result<()> {
        if self.uid > u32::MAX as u64 || self.gid > u32::MAX as u64 {
            return Err(fail("invalid Linux owner"));
        }
        if self.xattrs.iter().any(|(key, value)| {
            !key.starts_with("user.") || key.to_ascii_lowercase().starts_with("user.virtfs.") || key.len() > 255 || key.contains('\0')
                || value.len() > 65536
        }) {
            return Err(fail("unsupported Linux extended attribute"));
        }
        Ok(())
    }
}

#[derive(Clone, Debug, Eq, PartialEq)]
pub struct Entry {
    pub serial: u64,
    pub kind: InodeKind,
    pub portable: PortableMetadata,
    pub linux: LinuxMetadata,
    pub content: Option<ObjectId>,
}

pub type Tree = BTreeMap<String, Entry>;

pub fn path(text: &str) -> Result<String> {
    let mut text = text;
    while let Some(rest) = text.strip_prefix("./") { text = rest; }
    if text.starts_with('/') || text.contains('\\') {
        return Err(fail("invalid archive path"));
    }
    let text = text.trim_end_matches('/');
    let text = if text == "." { "" } else { text };
    LogicalPath::new(text)?;
    Ok(text.to_owned())
}
fn parent(path: &str) -> (&str, &str) {
    path.rsplit_once('/').unwrap_or(("", path))
}

pub fn load(reader: &dyn AuthenticatedObjects, root: ObjectId) -> Result<Tree> {
    let table = TreeTable::open(reader, FilesystemRootId(root))?;
    let mut tree = Tree::new();
    let mut pending = vec![(String::new(), table.root_serial())];
    let mut dirs = BTreeSet::new();
    while let Some((name, serial)) = pending.pop() {
        if tree.len() >= MAX_ENTRIES { return Err(fail("workspace entry limit")); }
        let value = table.value(reader, serial)?.ok_or_else(|| fail("missing inode"))?;
        let kind = value.kind;
        if kind == InodeKind::Directory {
            if !dirs.insert(serial) { return Err(fail("directory cycle")); }
            list_directory(reader, value.content_root, |child, serial| {
                let child = if name.is_empty() {
                    child.as_str().to_owned()
                } else {
                    format!("{name}/{}", child.as_str())
                };
                LogicalPath::new(&child)?;
                pending.push((child, serial));
                Ok(true)
            })?;
        }
        let portable = read_portable(reader, value.metadata_root, kind, &mut AttributeReadWork::default())?;
        let linux = read_linux(reader, value.metadata_root)?;
        tree.insert(name, Entry {
            serial, kind, portable, linux,
            content: (kind != InodeKind::Directory).then_some(value.content_root),
        });
    }
    validate(&tree)?;
    Ok(tree)
}

fn key(name: &str) -> layerfs_content::ContentResult<AttributeKey> {
    AttributeKey::new(METADATA_DOMAIN.to_owned(), name.as_bytes().to_vec())
}

fn read_linux(reader: &dyn AuthenticatedObjects, metadata: InodeMetadata) -> Result<LinuxMetadata> {
    let InodeMetadata::Root(root) = metadata else {
        return Err(fail("missing MiniRP Linux metadata"));
    };
    let mut work = AttributeReadWork::default();
    let length = read_opaque(reader, root, &key("length")?, 8, &mut work)?
        .ok_or_else(|| fail("missing MiniRP Linux metadata"))?;
    let length = usize::try_from(u64::from_be_bytes(length.try_into().map_err(|_| fail("invalid metadata length"))?))?;
    if length == 0 || length > METADATA_LIMIT { return Err(fail("invalid Linux metadata length")); }
    let mut data = Vec::with_capacity(length);
    for index in 0..length.div_ceil(ATTRIBUTE_BYTES) {
        let value = read_opaque(reader, root, &key(&format!("data-{index:04}"))?, ATTRIBUTE_BYTES, &mut work)?
            .ok_or_else(|| fail("missing Linux metadata chunk"))?;
        data.extend(value);
    }
    if data.len() != length { return Err(fail("invalid Linux metadata length")); }
    let decoded: LinuxMetadata = serde_json::from_slice(&data)?;
    decoded.validate()?;
    Ok(decoded)
}

fn save_metadata(objects: &mut FilesystemObjects<'_>, entry: &Entry) -> Result<InodeMetadata> {
    let payload = serde_json::to_vec(&entry.linux)?;
    if payload.len() > METADATA_LIMIT { return Err(fail("Linux metadata limit")); }
    let mut attrs = BTreeMap::new();
    attrs.insert(key("length")?, (payload.len() as u64).to_be_bytes().to_vec());
    for (index, bytes) in payload.chunks(ATTRIBUTE_BYTES).enumerate() {
        attrs.insert(key(&format!("data-{index:04}"))?, bytes.to_vec());
    }
    attrs.insert(AttributeKey::new("portable".into(), b"mode".to_vec())?, entry.portable.mode_bytes(entry.kind)?.to_vec());
    attrs.insert(AttributeKey::new("portable".into(), b"mtime".to_vec())?, entry.portable.mtime_bytes()?.to_vec());
    let mut rows = Vec::new();
    for (key, bytes) in attrs {
        let value_root = emit_value(objects, &bytes)?;
        rows.push(Ok(AttributeEntry { key, value_root }));
    }
    Ok(InodeMetadata::Root(build_attribute_tree(objects, rows.into_iter())?.0))
}

pub fn validate(tree: &Tree) -> Result<()> {
    if tree.len() > MAX_ENTRIES { return Err(fail("workspace entry limit")); }
    if !tree.get("").is_some_and(|e| e.kind == InodeKind::Directory) {
        return Err(fail("workspace has no root directory"));
    }
    let mut unique = BTreeMap::new();
    for (path, entry) in tree {
        LogicalPath::new(path)?;
        entry.portable.validate(entry.kind)?;
        entry.linux.validate()?;
        if !path.is_empty() && !tree.get(parent(path).0).is_some_and(|e| e.kind == InodeKind::Directory) {
            return Err(fail("missing or non-directory archive parent"));
        }
        if entry.kind != InodeKind::Directory && entry.content.is_none() {
            return Err(fail("missing file object"));
        }
        if entry.serial != 0 {
            if let Some(previous) = unique.insert(entry.serial, entry) {
                if entry.kind == InodeKind::Directory || previous != entry {
                    return Err(fail("inconsistent hardlink inode"));
                }
            }
        }
    }
    Ok(())
}

/// Allocate only new inodes, and reuse the actual previous serials for unchanged
/// paths. Each caller has a stable branch head and uses a conditional Commit.
pub fn allocate(tree: &mut Tree, catalog: &dyn HistoryCatalog, scope: InodeScope) -> Result<()> {
    let count = tree.values().filter(|entry| entry.serial == 0).count() as u64;
    if count != 0 {
        let mut serial = catalog.reserve_inodes(&ReserveRequest { scope: scope.object(), count })?.start;
        for entry in tree.values_mut().filter(|entry| entry.serial == 0) {
            entry.serial = serial;
            serial += 1;
        }
    }
    Ok(())
}

pub fn save(storage: &Storage, catalog: &dyn HistoryCatalog, scope: InodeScope, tree: &Tree,
    previous:Option<(&Tree,ObjectId)>) -> Result<ObjectId> {
    validate(tree)?;
    if let Some((old,root))=previous{if old==tree{return Ok(root);}}
    let reader = storage.reader()?;
    let base=previous.map(|(_,root)|TreeTable::open(&reader,FilesystemRootId(root))).transpose()?;
    let mut former_inodes=BTreeMap::<u64,&Entry>::new();
    let mut former_refs=BTreeMap::<u64,u64>::new();
    let mut former_dirs=BTreeMap::<u64,BTreeMap<PathName,u64>>::new();
    if let Some((old,_))=previous{
        for (name,entry) in old{
            former_inodes.insert(entry.serial,entry);
            if entry.kind==InodeKind::Directory{former_dirs.entry(entry.serial).or_default();}
            if !name.is_empty(){
                let (parent,name)=parent(name);
                former_dirs.entry(old[parent].serial).or_default().insert(PathName::new(name)?,entry.serial);
                *former_refs.entry(entry.serial).or_default()+=1;
            }
        }
    }
    let save = storage.begin_save()?;
    let (root, hints) = {
        let mut sink = save.sink();
        let mut objects = FilesystemObjects::new(&reader, &mut sink);
        let mut directories = BTreeMap::<u64, BTreeMap<PathName, u64>>::new();
        let mut refs = BTreeMap::<u64, u64>::new();
        let mut inodes = BTreeMap::new();
        let mut hints = Vec::<BindingHint>::new();
        for (path, entry) in tree {
            if entry.serial == 0 { return Err(fail("unallocated inode")); }
            inodes.insert(entry.serial, entry);
            if entry.kind == InodeKind::Directory { directories.entry(entry.serial).or_default(); }
            if !path.is_empty() {
                let (parent, name) = parent(path);
                let parent = tree[parent].serial;
                let name = PathName::new(name)?;
                directories.entry(parent).or_default().insert(name.clone(), entry.serial);
                *refs.entry(entry.serial).or_default() += 1;
                if former_dirs.get(&parent).and_then(|entries|entries.get(&name))!=Some(&entry.serial){
                    hints.push(BindingHint { child: entry.serial, parent, name: name.as_bytes().to_vec() });
                }
            }
        }
        let mut rows = Vec::with_capacity(inodes.len());
        let mut changes=BTreeMap::<u64,Option<InodeValue>>::new();
        for (serial, entry) in &inodes {
            let serial=*serial;
            let former=former_inodes.get(&serial).copied();
            let namespace_ref_count=refs.get(&serial).copied().unwrap_or_default();
            let bindings_changed=directories.get(&serial)!=former_dirs.get(&serial);
            if former==Some(*entry) && !bindings_changed &&
                namespace_ref_count==former_refs.get(&serial).copied().unwrap_or_default(){continue;}
            let old_value=match (&base,former){(Some(base),Some(_))=>base.value(&reader,serial)?,_=>None};
            let content_root = if let Some(children) = directories.remove(&serial) {
                if !bindings_changed{
                    old_value.ok_or_else(||fail("missing original directory"))?.content_root
                }else if children.is_empty(){empty_directory(&mut objects)?.0}
                else if let Some(old_value)=old_value.filter(|value|value.kind==InodeKind::Directory){
                    let former_children=former_dirs.get(&serial).ok_or_else(||fail("missing original directory bindings"))?;
                    let mut updates=BTreeMap::new();
                    for (name,inode) in &children{
                        if former_children.get(name)!=Some(inode){updates.insert(name.clone(),Some(*inode));}
                    }
                    for name in former_children.keys(){if !children.contains_key(name){updates.insert(name.clone(),None);}}
                    apply_bindings(&mut objects,Some(DirectoryRootHandle(old_value.content_root)),
                        updates.into_iter().map(Ok),MAXIMUM_SCRATCH_BYTES,&mut |_,_|Ok(()))?.0.0
                }else{build_directory(&mut objects,children.into_iter().map(Ok))?.0.0}
            } else {
                entry.content.ok_or_else(|| fail("missing file object"))?
            };
            let metadata_root=if former.is_some_and(|old|old.kind==entry.kind
                && old.portable==entry.portable && old.linux==entry.linux){
                old_value.ok_or_else(||fail("missing original inode metadata"))?.metadata_root
            }else{save_metadata(&mut objects,entry)?};
            let value = InodeValue {
                kind: entry.kind,
                namespace_ref_count,
                content_root,
                metadata_root,
            };
            value.validate(serial == tree[""].serial)?;
            if base.is_none(){rows.push(Ok((serial,value)));}
            else if old_value!=Some(value){changes.insert(serial,Some(value));}
        }
        for serial in former_inodes.keys(){if !inodes.contains_key(serial){changes.insert(*serial,None);}}
        let table=if let Some(base)=base{
            apply_inode_values(&mut objects,Some(base.root.inode_table()),changes.into_iter().map(Ok),MAXIMUM_SCRATCH_BYTES)?.0
        }else{build_table(&mut objects,rows.into_iter())?.0};
        let root = FilesystemRoot::new(profile_id(), scope, tree[""].serial, table)?;
        let object = FinalizedObject::new(ObjectRole::FilesystemRoot, root.encode()?)?.with_references(vec![table]);
        let root = objects.emit(object)?;
        // Binding hints are required by upstream file history. They describe
        // only already allocated inodes and are idempotent.
        (root, hints)
    };
    save.finish()?;
    for batch in hints.chunks(4096) { catalog.record_bindings(batch)?; }
    Ok(root)
}

pub fn symlink(storage: &Storage, target: &[u8]) -> Result<ObjectId> {
    let reader = storage.reader()?;
    let save = storage.begin_save()?;
    let root = {
        let mut sink = save.sink();
        let mut objects = FilesystemObjects::new(&reader, &mut sink);
        emit_symlink(&mut objects, SymlinkTarget::new(target.to_vec())?)?
    };
    save.finish()?;
    Ok(root)
}
