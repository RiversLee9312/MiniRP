//! MiniRP's headless LayerFS adapter. Native execution environments remain
//! platform-owned; this process owns only a private local Store and transfers.
mod archive;
mod tree;
mod native;
mod transfer;
#[cfg(target_os="android")] mod proot_links;
#[cfg(windows)] mod windows;

use layerfs_content::{
    FileView,
    filesystem::{profile_id, scope_for_seed, tree::attribute::PortableMetadata, InodeScope},
    object::inode_leaf::InodeKind,
    ObjectId,
};
use layerfs_history::{
    BranchId, BranchSnapshot, CommitMeta, CommitOutcome, CommitRequest, CommitVia, ForkRequest,
    ForkSource, HistoryCatalog, HistoryCatalogConfig, HistoryName, LayerStackId, NodeId,
    StackInitialization,
};
use layerfs_persistence::{PersistenceConfig, SqliteAcquisitionSchema, SqliteHandles, SqlitePersistenceProfile};
use layerfs_storage::{Storage, StoragePolicy};
use layerfs_telemetry::timer::Timing;
use serde::{Deserialize, Serialize};
use serde_json::{json, Value};
use std::{collections::BTreeMap, fs::{self, File, OpenOptions}, io::{self, Read, Write}, path::{Path, PathBuf}};

pub type Result<T> = std::result::Result<T, Box<dyn std::error::Error>>;
pub fn fail(message: &str) -> Box<dyn std::error::Error> { io::Error::other(message).into() }

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Request {
    op: String,
    store: PathBuf,
    project: Option<String>,
    branch: Option<String>,
    revision: Option<String>,
    from: Option<String>,
    expected: Option<String>,
    input: Option<PathBuf>,
    output: Option<PathBuf>,
    message: Option<String>,
    #[serde(default)]
    partial: bool,
    #[serde(default)]
    removed: Vec<String>,
    roots: Option<Vec<transfer::Reference>>,
    input_tree: Option<PathBuf>,
    output_tree: Option<PathBuf>,
    tree_format: Option<String>,
    index: Option<String>,
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Identity {
    version: u32,
    binding: [u8;32],
    cursor: [u8;32],
}

struct Bridge {
    handles: SqliteHandles,
    storage: Storage,
    _lock: File,
}

fn required<'a,T>(value: &'a Option<T>, field: &str) -> Result<&'a T> {
    value.as_ref().ok_or_else(|| fail(&format!("missing {field}")))
}
fn uuid(text: &str) -> Result<[u8;16]> {
    if text.len() != 36 || text.as_bytes().iter().enumerate().any(|(i,b)| {
        if matches!(i,8|13|18|23) { *b != b'-' }
        else { !b.is_ascii_digit() && !(b'a'..=b'f').contains(b) }
    }) { return Err(fail("invalid UUID")); }
    Ok(hex::decode(text.replace('-', ""))?.try_into().map_err(|_| fail("invalid UUID"))?)
}
fn node(text: &str) -> Result<NodeId> {
    if text.len() != 66 { return Err(fail("invalid revision")); }
    Ok(NodeId::from_slice(&hex::decode(text)?)?)
}
fn head(snapshot: &BranchSnapshot) -> NodeId {
    snapshot.branch.head_commit.map(NodeId::Commit).unwrap_or(NodeId::Layer(snapshot.branch.base_layer))
}
fn answer(revision: NodeId, root: ObjectId) -> Value {
    json!({"ok":true,"revision":hex::encode(revision.as_slice()),"tree":hex::encode(root.as_bytes())})
}

/// Trusted local Store paths are supplied only by MiniRP host code. Avoid
/// opening a symlink/reparse path, a shared directory, or a network volume.
fn private_store(path: &Path, create: bool) -> Result<()> {
    if !path.is_absolute() { return Err(fail("Store directory must be absolute")); }
    if !path.exists() && create {
        #[cfg(unix)] {
            use std::os::unix::fs::DirBuilderExt;
            fs::DirBuilder::new().mode(0o700).create(path)?;
        }
        #[cfg(windows)] fs::create_dir(path)?;
    }
    let meta = fs::symlink_metadata(path)?;
    if !meta.is_dir() || meta.file_type().is_symlink() { return Err(fail("Store is not a private directory")); }
    #[cfg(unix)] {
        use std::os::unix::fs::MetadataExt;
        use std::ffi::CString;
        use std::os::unix::ffi::OsStrExt;
        if meta.uid() != unsafe { libc::geteuid() } || meta.mode() & 0o077 != 0 {
            return Err(fail("Store must be owned by the current user and mode 0700"));
        }
        #[cfg(target_os = "android")]
        {
            let canonical = path.canonicalize()?;
            let names:Vec<_> = canonical.components().filter_map(|part| match part {
                std::path::Component::Normal(name)=>name.to_str(), _=>None
            }).collect();
            let package_end = match names.as_slice() {
                ["data","data",_package,_rest @ ..] => 3,
                ["data","user",user,_package,_rest @ ..] if user.bytes().all(|b|b.is_ascii_digit()) => 4,
                _=>return Err(fail("Store is outside Android app-private data")),
            };
            if names.len()<=package_end {return Err(fail("Store must be beneath Android app data"));}
            let app_root=Path::new("/").join(names[..package_end].join("/"));
            let app_meta=fs::symlink_metadata(app_root)?;
            if app_meta.uid()!=meta.uid() || !app_meta.is_dir() || app_meta.mode()&0o022!=0{
                return Err(fail("Android app-private data ownership mismatch"));
            }
        }
        let path = CString::new(path.as_os_str().as_bytes())?;
        let mut stat = std::mem::MaybeUninit::<libc::statfs>::uninit();
        if unsafe { libc::statfs(path.as_ptr(),stat.as_mut_ptr()) } != 0 { return Err(io::Error::last_os_error().into()); }
        let stat = unsafe { stat.assume_init() };
        #[cfg(target_os = "linux")]
        if !matches!(stat.f_type as u32,0xef53|0x58465342|0x9123683e) {
            return Err(fail("Store volume must be local ext4, XFS or Btrfs"));
        }
        #[cfg(target_os = "android")]
        if !matches!(stat.f_type as u32,0xef53|0xf2f52010) {
            return Err(fail("Android Store volume must be app-private ext4 or F2FS"));
        }
        #[cfg(target_os = "macos")]
        {
            let fs_type = unsafe { std::ffi::CStr::from_ptr(stat.f_fstypename.as_ptr()) }.to_bytes();
            if !matches!(fs_type,b"apfs"|b"hfs") { return Err(fail("Store volume must be local APFS or HFS")); }
        }
    }
    #[cfg(windows)] {
        windows::private_store(path,create)?;
    }
    #[allow(unreachable_code)] Ok(())
}

fn regular(path: &Path) -> Result<()> {
    match fs::symlink_metadata(path) {
        Ok(meta) if meta.is_file() && !meta.file_type().is_symlink() => {
            #[cfg(unix)] {
                use std::os::unix::fs::MetadataExt;
                if meta.uid()!=unsafe{libc::geteuid()} || meta.nlink()!=1 || meta.mode()&0o022!=0 {
                    return Err(fail("Store member owner or linkage mismatch"));
                }
            }
            #[cfg(windows)] {
                windows::private_file(path,&meta)?;
            }
            Ok(())
        },
        Err(e) if e.kind() == io::ErrorKind::NotFound => Ok(()),
        _ => Err(fail("Store member is not a regular file")),
    }
}
impl Bridge {
    fn open(path: &Path, create: bool) -> Result<Self> {
        private_store(path,create)?;
        #[cfg(windows)]
        let canonical = fs::canonicalize(path)?;
        #[cfg(windows)]
        let path = canonical.as_path();
        let lock_path = path.join("bridge.lock");
        regular(&lock_path)?;
        let lock = OpenOptions::new().read(true).write(true).create(true).truncate(false).open(lock_path)?;
        lock.lock()?;
        let identity_path = path.join("identity.json");
        let store = path.join("store.sqlite");
        for name in ["identity.json","store.sqlite","store.sqlite-wal","store.sqlite-shm","store.sqlite-journal",".layerfs-writer.lock"] {
            regular(&path.join(name))?;
        }
        if !identity_path.exists() {
            if !create || store.exists() { return Err(fail("missing Store identity")); }
            let mut identity = Identity {version:1,binding:[0;32],cursor:[0;32]};
            getrandom::fill(&mut identity.binding).map_err(|_| fail("system randomness unavailable"))?;
            getrandom::fill(&mut identity.cursor).map_err(|_| fail("system randomness unavailable"))?;
            let temporary = path.join("identity.new");
            let mut file = OpenOptions::new().create_new(true).write(true).open(&temporary)?;
            serde_json::to_writer(&mut file,&identity)?;
            file.sync_all()?;
            drop(file);
            fs::rename(temporary,&identity_path)?;
        }
        let identity: Identity = serde_json::from_reader(File::open(&identity_path)?)?;
        if identity.version != 1 { return Err(fail("unsupported Store identity version")); }
        let config = PersistenceConfig::sqlite(&store)
            .with_sqlite_profile(SqlitePersistenceProfile::Durable)
            .with_sqlite_acquisition(SqliteAcquisitionSchema::Tables);
        let handles = if store.exists() {
            SqliteHandles::open_writable(config,&identity.binding,identity.cursor)?
        } else {
            if !create { return Err(fail("Store missing")); }
            SqliteHandles::create(config,StoragePolicy::frozen_default(),&HistoryCatalogConfig {
                binding_key:identity.binding.to_vec(),cursor_key:identity.cursor,incarnation:1,
            })?
        };
        let storage = Storage::new(handles.storage.clone())?;
        Ok(Self { handles,storage,_lock:lock })
    }
    fn history(&self) -> &dyn HistoryCatalog { &self.handles.history }

    fn root(&self, project: LayerStackId, revision: NodeId) -> Result<ObjectId> {
        let (owner,root) = match revision {
            NodeId::Commit(id) => {
                let record = self.history().commit(id)?.ok_or_else(|| fail("revision not found"))?;
                (record.stack,record.root)
            },
            NodeId::Layer(id) => {
                let record = self.history().layer(id)?.ok_or_else(|| fail("revision not found"))?;
                (record.stack,record.root)
            }
        };
        if project != owner { return Err(fail("revision belongs to another project")); }
        Ok(root)
    }
    fn branch(&self, project: LayerStackId, branch: BranchId) -> Result<BranchSnapshot> {
        let snapshot = self.history().branch_snapshot(branch)?.ok_or_else(|| fail("branch not found"))?;
        if snapshot.branch.stack != project { return Err(fail("branch belongs to another project")); }
        Ok(snapshot)
    }
    fn logical(&self, tree: &tree::Tree) -> Result<u64> {
        let reader = self.storage.reader()?;
        let mut total = 0_u64;
        let mut lengths = BTreeMap::new();
        for entry in tree.values().filter(|e| e.kind == InodeKind::RegularFile) {
            let root = entry.content.ok_or_else(|| fail("missing file root"))?;
            let length = if let Some(length) = lengths.get(&root) { *length }
            else {
                let view = Timing::disabled("minirp.file-size",|scope| FileView::open(&reader,root,scope.child("file"))).0?;
                let length = view.logical_len();
                lengths.insert(root,length);
                length
            };
            total = total.checked_add(length).ok_or_else(|| fail("logical byte overflow"))?;
        }
        Ok(total)
    }
    fn read_tree(&self, root: ObjectId) -> Result<tree::Tree> {
        tree::load(&self.storage.reader()?,root)
    }
    fn initial_tree(&self) -> tree::Tree {
        tree::Tree::from([(String::new(),tree::Entry {
            serial:0,kind:InodeKind::Directory,
            portable:PortableMetadata {mode:0o755,mtime_seconds:0,mtime_nanoseconds:0},
            linux:tree::LinuxMetadata {uid:1000,gid:1000,..Default::default()},
            content:None,
        })])
    }
    fn execute(&self, request: &Request) -> Result<Value> {
        if request.op == "ensure" { return Ok(json!({"ok":true})); }
        if matches!(request.op.as_str(),"backup"|"verify-backup") {
            return transfer::execute(self,&request);
        }
        if request.roots.is_some() { return Err(fail("filtered backup unavailable")); }
        let project_name = required(&request.project,"project")?;
        let project = LayerStackId::from_authority(uuid(project_name)?);
        let branch = || -> Result<BranchId> {
            Ok(BranchId::from_authority(uuid(required(&request.branch,"branch")?)?))
        };
        match request.op.as_str() {
            "project-init" => {
                let branch_id = branch()?;
                if let Some(stack) = self.history().layer_stack(project)? {
                    if stack.name.as_str() != project_name { return Err(fail("project identity conflict")); }
                    // Recover the one interrupted step between durable genesis
                    // creation and its initial Branch. Never import the input
                    // a second time over an existing project.
                    let snapshot = match self.history().branch_snapshot(branch_id)? {
                        Some(snapshot) if snapshot.branch.stack==project=>snapshot,
                        Some(_)=>return Err(fail("branch belongs to another project")),
                        None=>self.history().fork(&ForkRequest{
                            stack:project,branch:branch_id,name:HistoryName::new(required(&request.branch,"branch")?)?,
                            source:ForkSource::Layer(stack.head_layer),
                        })?,
                    };
                    return Ok(answer(head(&snapshot),snapshot.effective_root));
                }
                let scope = scope_for_seed(ObjectId::for_bytes(project.as_slice()).to_bytes());
                let mut imported = if let Some(input) = &request.input {
                    archive::import(&self.storage,input,&tree::Tree::new(),false,&[])?
                } else {
                    archive::Imported {tree:self.initial_tree(),links:BTreeMap::new(),files_read:0,bytes_read:0}
                };
                archive::resolve_links(&mut imported,self.history(),scope)?;
                let root = tree::save(&self.storage,self.history(),scope,&imported.tree,None)?;
                let stack = self.history().initialize_layerstack(&StackInitialization {
                    stack:project,name:HistoryName::new(project_name)?,scope:scope.object(),profile:profile_id(),
                    genesis_root:root,logical:self.logical(&imported.tree)?,
                })?;
                let snapshot = self.history().fork(&ForkRequest {
                    stack:project,branch:branch_id,name:HistoryName::new(required(&request.branch,"branch")?)?,
                    source:ForkSource::Layer(stack.head_layer),
                })?;
                Ok(answer(head(&snapshot),snapshot.effective_root))
            },
            "branch-fork" => {
                let revision = node(required(&request.revision,"revision")?)?;
                self.root(project,revision)?;
                let branch_id = branch()?;
                if let Some(existing)=self.history().branch_snapshot(branch_id)?{
                    if existing.branch.stack!=project || existing.branch.forked_from!=Some(revision){
                        return Err(fail("branch identity conflict"));
                    }
                    return Ok(answer(head(&existing),existing.effective_root));
                }
                let source = match revision {
                    NodeId::Layer(id) => ForkSource::Layer(id),
                    NodeId::Commit(id) => {
                        let commit = self.history().commit(id)?.ok_or_else(|| fail("commit missing"))?;
                        let source = commit.meta.branch.ok_or_else(|| fail("commit has no source branch"))?;
                        ForkSource::Commit {branch:source,commit:id}
                    },
                };
                let snapshot = self.history().fork(&ForkRequest {
                    stack:project,branch:branch_id,name:HistoryName::new(required(&request.branch,"branch")?)?,source,
                })?;
                Ok(answer(head(&snapshot),snapshot.effective_root))
            },
            "inspect" => {
                let live = if request.branch.is_some() { Some(self.branch(project,branch()?)?) } else { None };
                let revision = match &request.revision {
                    Some(revision) => node(revision)?,
                    None => head(live.as_ref().ok_or_else(||fail("missing revision or branch"))?),
                };
                let mut result=answer(revision,self.root(project,revision)?);
                if let Some(live)=live{result["head"]=json!(hex::encode(head(&live).as_slice()));}
                Ok(result)
            },
            "materialize" | "verify-tree" => {
                let format=tree_mapping(request)?;
                let revision_text=required(&request.revision,"revision")?;
                let revision=node(revision_text)?;
                let root=self.root(project,revision)?;
                let after=self.read_tree(root)?;
                let working=request.output_tree.as_ref().or(request.input_tree.as_ref()).ok_or_else(||fail("missing working tree"))?;
                let index=index_path(request)?;
                let before=if let Some(from)=&request.from{self.read_tree(self.root(project,node(from)?)?)?}
                    else{tree::Tree::new()};
                let mut result=answer(revision,root);
                if request.op=="materialize"{
                    let (cache,files,bytes)=native::materialize(&self.storage.reader()?,working,&before,&after,format,&index,revision_text)?;
                    cache.write(&index,revision_text)?;
                    result["files_written"]=json!(files);result["bytes_written"]=json!(bytes);
                    result["changed"]=json!(archive::changed(&before,&after).0.len());
                }else{
                    let cache=native::Index::load(&index,working,revision_text)?;
                    let (mut imported,captured)=native::scan(&self.storage,working,&after,cache.as_ref(),format)?;
                    if imported.tree.values().any(|e|e.serial==0){return Err(fail("working tree does not match revision"));}
                    let snapshot=self.history().layer_stack(project)?.ok_or_else(||fail("project missing"))?;
                    archive::resolve_links(&mut imported,self.history(),InodeScope::from_object(snapshot.scope))?;
                    if imported.tree!=after{return Err(fail("working tree does not match revision"));}
                    captured.write(&index,revision_text)?;
                    result["files_read"]=json!(imported.files_read);result["bytes_read"]=json!(imported.bytes_read);
                }
                Ok(result)
            },
            "snapshot-export" | "snapshot-diff" => {
                let revision = node(required(&request.revision,"revision")?)?;
                let root = self.root(project,revision)?;
                let tree = self.read_tree(root)?;
                let output = required(&request.output,"output")?;
                let (selection,removed) = if request.op == "snapshot-diff" {
                    let before = node(required(&request.from,"from")?)?;
                    let old = self.read_tree(self.root(project,before)?)?;
                    let (selection,removed) = archive::changed(&old,&tree);
                    (Some(selection),removed)
                } else { (None,Vec::new()) };
                let changed = selection.as_ref().map_or(tree.len(),|paths|paths.len());
                let (files,bytes) = archive::export(&self.storage.reader()?,&tree,output,selection.as_ref())?;
                let mut result = answer(revision,root);
                result["removed"] = json!(removed);
                result["changed"] = json!(changed);
                result["files_written"] = json!(files);
                result["bytes_written"] = json!(bytes);
                Ok(result)
            },
            "snapshot-commit" => {
                let expected = node(required(&request.expected,"expected")?)?;
                let branch_id = branch()?;
                let snapshot = self.branch(project,branch_id)?;
                if head(&snapshot) != expected { return Err(fail("HeadMoved")); }
                let before_statistics=self.history().statistics()?;
                let old = self.read_tree(snapshot.effective_root)?;
                let mut captured=None;
                let mut imported = if let Some(input)=&request.input_tree {
                        let format=tree_mapping(request)?;
                        let index=index_path(request)?;
                        let cache=native::Index::load(&index,input,required(&request.expected,"expected")?)?;
                        let (imported,cache)=native::scan(&self.storage,input,&old,cache.as_ref(),format)?;
                        captured=Some((cache,index));
                        imported
                } else {
                    archive::import(&self.storage,required(&request.input,"input")?,&old,request.partial,&request.removed)?
                };
                let scope = InodeScope::from_object(snapshot.scope);
                archive::resolve_links(&mut imported,self.history(),scope)?;
                let root = tree::save(&self.storage,self.history(),scope,&imported.tree,Some((&old,snapshot.effective_root)))?;
                let mut meta = CommitMeta::new(CommitVia::Workspace);
                meta.message = request.message.clone();
                meta.statistics.logical = self.logical(&imported.tree)?;
                let outcome = self.history().commit_branch(&CommitRequest{
                    branch:branch_id,expected_head:snapshot.branch.head_commit,expected_base:snapshot.branch.base_layer,
                    expected_root:snapshot.effective_root,candidate_root:root,profile:snapshot.profile,scope:snapshot.scope,
                    second_parent:None,meta,force:false,required_head:Some(expected),
                })?;
                let (revision,unchanged) = match outcome {
                    CommitOutcome::Committed{record,..} => (NodeId::Commit(record.id),false),
                    CommitOutcome::UpToDate{head,..} => (head.map(NodeId::Commit).unwrap_or(NodeId::Layer(snapshot.branch.base_layer)),true),
                };
                let verified = self.branch(project,branch_id)?;
                if head(&verified) != revision || verified.effective_root != root {
                    return Err(fail("commit acknowledgment did not match readback"));
                }
                let (changed,removed) = archive::changed(&old,&imported.tree);
                let mut result = answer(revision,root);
                result["unchanged"] = json!(unchanged);
                result["changed"] = json!(changed.len()+removed.len());
                result["files_read"] = json!(imported.files_read);
                result["bytes_read"] = json!(imported.bytes_read);
                let after_statistics=self.history().statistics()?;
                result["bytes_written"]=json!(after_statistics.stored.checked_sub(before_statistics.stored).ok_or_else(||fail("Store statistics moved backwards"))?);
                result["canonical_bytes_written"]=json!(after_statistics.canonical.checked_sub(before_statistics.canonical).ok_or_else(||fail("Store statistics moved backwards"))?);
                if let Some((cache,path))=captured{cache.write(&path,&hex::encode(revision.as_slice()))?;}
                Ok(result)
            },
            _ => Err(fail("unknown LayerFS operation")),
        }
    }
}

fn tree_mapping(request:&Request)->Result<native::TreeFormat>{
    match request.tree_format.as_deref().unwrap_or("posix") {
        "posix"=>{
            #[cfg(windows)] return Err(fail("Windows working tree requires mapped virtual metadata"));
            #[cfg(unix)] Ok(native::TreeFormat::Posix)
        },
        "qemu-mapped-xattr"=>Ok(native::TreeFormat::Mapped),
        #[cfg(target_os="android")] "proot-link2symlink"=>Ok(native::TreeFormat::ProotLinks),
        _=>Err(fail("working tree format unsupported")),
    }
}
fn index_path(request:&Request)->Result<PathBuf>{
    let key=required(&request.index,"index")?;
    uuid(key)?;
    let path=request.store.join(format!("index-{key}.json"));
    regular(&path)?;
    Ok(path)
}

fn run() -> Result<Value> {
    let mut input = Vec::new();
    io::stdin().take(16*1024*1024+1).read_to_end(&mut input)?;
    if input.len()>16*1024*1024 { return Err(fail("request limit")); }
    let request: Request = serde_json::from_slice(&input)?;
    let bridge = Bridge::open(&request.store,matches!(request.op.as_str(),"ensure"|"restore"|"verify-backup"))?;
    if request.op=="restore" { return transfer::restore(bridge,&request); }
    bridge.execute(&request)
}
fn main() {
    let (result,code) = match run() {
        Ok(value) => (value,0),
        Err(error) => (json!({"ok":false,"error":{"code":if error.to_string()=="HeadMoved" {"HeadMoved"}else{"LayerFS"},"message":error.to_string()}}),1),
    };
    let mut out = io::stdout().lock();
    let written = serde_json::to_writer(&mut out,&result).is_ok() && out.write_all(b"\n").is_ok() && out.flush().is_ok();
    drop(out);
    std::process::exit(if written {code}else{2});
}

