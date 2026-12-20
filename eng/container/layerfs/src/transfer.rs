//! Scoped archive transfer. A new SQLite Store contains only the requested
//! history's authenticated canonical objects and replayed upstream records.
//! The original Store is never copied wholesale into a room archive.
use crate::{fail,head,node,required,uuid,Bridge,Request,Result};
use layerfs_content::{AuthenticatedObjects,FinalizedObject,ObjectId,ObjectRole,
    filesystem::InodeScope};
use layerfs_history::{
    BindingHint,BranchId,BranchRecord,CommitId,CommitOutcome,CommitRecord,CommitRequest,ForkRequest,
    ForkSource,HistoryCatalog,LayerRecord,LayerStackId,LayerStackRecord,NodeId,Page,
    ReserveRequest,StackInitialization,
};
use layerfs_persistence::diagnostic::{Options,Outcome};
use layerfs_storage::Storage;
use layerfs_telemetry::timer::Timing;
use serde::{Deserialize,Serialize};
use serde_json::{json,Value};
use std::{collections::{BTreeMap,BTreeSet,HashSet},fs::{self,File,OpenOptions},io,path::{Path,PathBuf}};

#[derive(Clone,Debug,Eq,Ord,PartialEq,PartialOrd,Serialize,Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Reference{
    project:String,branch:String,revision:String,tree:String,
}
struct Plan{
    projects:BTreeMap<LayerStackId,LayerStackRecord>,
    genesis:BTreeMap<LayerStackId,LayerRecord>,
    branches:BTreeMap<BranchId,BranchRecord>,
    commits:BTreeMap<CommitId,CommitRecord>,
}
impl Plan{
    fn collect(source:&Bridge,refs:&[Reference])->Result<Self>{
        if refs.len()>1_000_000{return Err(fail("archive reference limit"));}
        let mut projects=BTreeMap::new();let mut genesis=BTreeMap::new();
        let mut branches=BTreeMap::new();let mut commits=BTreeMap::new();
        let mut pending_nodes=Vec::new();let mut pending_branches=Vec::new();
        let mut visited=BTreeSet::new();
        for reference in refs{
            let project=LayerStackId::from_authority(uuid(&reference.project)?);
            let branch=BranchId::from_authority(uuid(&reference.branch)?);
            let revision=node(&reference.revision)?;
            if hex::encode(source.root(project,revision)?.as_bytes())!=reference.tree{
                return Err(fail("archive reference tree mismatch"));
            }
            let snapshot=source.branch(project,branch)?;
            if head(&snapshot)!=revision && !source.history().is_ancestor(revision,head(&snapshot))?{
                return Err(fail("archive reference is outside branch history"));
            }
            pending_nodes.push((project,revision));pending_branches.push((project,branch));
        }
        while !pending_nodes.is_empty() || !pending_branches.is_empty(){
            if visited.len()+branches.len()>1_000_000{return Err(fail("archive history limit"));}
            if let Some((project,branch))=pending_branches.pop(){
                if branches.contains_key(&branch){continue;}
                let record=source.history().branch_any(branch)?.ok_or_else(||fail("archive source branch missing"))?;
                if record.stack!=project{return Err(fail("archive branch scope mismatch"));}
                pending_nodes.push((project,record.forked_from.unwrap_or(NodeId::Layer(record.base_layer))));
                pending_nodes.push((project,NodeId::Layer(record.base_layer)));
                // Never retain the origin Branch's unrelated later head.
                branches.insert(branch,record);
            }else if let Some((project,revision))=pending_nodes.pop(){
                if !visited.insert(revision){continue;}
                source.root(project,revision)?;
                if !projects.contains_key(&project){
                    let stack=source.history().layer_stack(project)?.ok_or_else(||fail("archive source project missing"))?;
                    let layer=source.history().layer(stack.head_layer)?.ok_or_else(||fail("archive genesis missing"))?;
                    if layer.parent.is_some() || layer.source_commit.is_some(){return Err(fail("published Layer histories are unsupported by MiniRP"));}
                    genesis.insert(project,layer);projects.insert(project,stack);
                }
                match revision{
                    NodeId::Layer(id)=>{
                        if genesis[&project].id!=id{return Err(fail("unexpected non-genesis Layer"));}
                    },
                    NodeId::Commit(id)=>{
                        let record=source.history().commit(id)?.ok_or_else(||fail("archive Commit missing"))?;
                        if record.second_parent.is_some() || record.meta.merged_from.is_some() || record.meta.displaced.is_some(){
                            return Err(fail("unsupported merged or forced historical Commit"));
                        }
                        let branch=record.meta.branch.ok_or_else(||fail("archive Commit origin missing"))?;
                        pending_branches.push((project,branch));
                        pending_nodes.push((project,NodeId::Layer(record.base_layer)));
                        if let Some(parent)=record.parent{pending_nodes.push((project,NodeId::Commit(parent)));}
                        commits.insert(id,record);
                    }
                }
            }
        }
        Ok(Self{projects,genesis,branches,commits})
    }
    fn roots(&self)->impl Iterator<Item=(LayerStackId,ObjectId)>+'_{
        self.genesis.values().map(|record|(record.stack,record.root))
            .chain(self.commits.values().map(|record|(record.stack,record.root)))
    }
}

fn node_exists(history:&dyn HistoryCatalog,node:NodeId)->Result<bool>{
    Ok(match node{NodeId::Layer(id)=>history.layer(id)?.is_some(),NodeId::Commit(id)=>history.commit(id)?.is_some()})
}
fn fork_source(history:&dyn HistoryCatalog,node:NodeId)->Result<ForkSource>{
    Ok(match node{
        NodeId::Layer(id)=>ForkSource::Layer(id),
        NodeId::Commit(id)=>{
            let record=history.commit(id)?.ok_or_else(||fail("missing fork Commit"))?;
            ForkSource::Commit{branch:record.meta.branch.ok_or_else(||fail("missing fork origin"))?,commit:id}
        }
    })
}

/// Authenticate and copy only the logical closure with LayerFS's public C1
/// admission and C2 Save. Physical pack/delta encoding is chosen by upstream.
fn objects(source:&Storage,target:Option<&Storage>,plan:&Plan)->Result<u64>{
    let reader=source.reader()?;
    let policy=source.policy().construction();
    let mut seen=HashSet::new();let mut canonical_bytes=0_u64;
    let save=target.map(Storage::begin_save).transpose()?;
    for (project,root) in plan.roots(){
        let scope=InodeScope::from_object(plan.projects[&project].scope);
        let mut pending=vec![(root,None::<FinalizedObject>)];
        while let Some((id,ready))=pending.pop(){
            if let Some(object)=ready{
                if let Some(save)=&save{save.accept(object)?;}
                continue;
            }
            if !seen.insert(id){continue;}
            if seen.len()>50_000_000{return Err(fail("archive object limit"));}
            let bytes=reader.read_canonical(id)?;
            canonical_bytes=canonical_bytes.checked_add(bytes.len() as u64).ok_or_else(||fail("archive byte count overflow"))?;
            // Role-specific upstream decoders reject every incompatible
            // canonical body; do not trust role names supplied by an archive.
            let mut selected=None;
            for code in 1..=13{
                let role=ObjectRole::from_code(code)?;
                let admitted=Timing::disabled("minirp.transfer-admit",|scope_time|
                    FinalizedObject::admit(id,role,bytes.clone(),policy,scope,scope_time.child("validate"))).0;
                if let Ok(object)=admitted{
                    if selected.replace(object).is_some(){return Err(fail("ambiguous canonical object role"));}
                }
            }
            let object=selected.ok_or_else(||fail("invalid canonical object"))?;
            let references=object.references().to_vec();
            pending.push((id,Some(object)));
            for child in references.into_iter().rev(){pending.push((child,None));}
        }
    }
    if let Some(save)=save{save.finish()?;}
    Ok(canonical_bytes)
}

fn copy(source:&Bridge,target:&Bridge,plan:&Plan)->Result<()>{
    // Never overwrite or silently combine independently allocated histories
    // in a shared inode scope. Replay an absent project, or add references to
    // an already identical project/known revision graph.
    let mut existing=BTreeSet::new();
    for (id,source_stack) in &plan.projects{
        if let Some(stack)=target.history().layer_stack(*id)?{
            if stack!=*source_stack{return Err(fail("archive project identity conflict"));}
            existing.insert(*id);
        }
    }
    for (id,record) in &plan.commits{
        if let Some(other)=target.history().commit(*id)?{
            if other!=*record{return Err(fail("archive Commit identity conflict"));}
        }else if existing.contains(&record.stack){
            return Err(fail("archive has new history in an existing allocation scope"));
        }
    }
    for (id,record) in &plan.branches{
        if let Some(other)=target.history().branch_any(*id)?{
            if other.stack!=record.stack || other.name!=record.name || other.base_layer!=record.base_layer ||
                other.forked_from!=record.forked_from{
                return Err(fail("archive branch identity conflict"));
            }
        }
    }
    objects(&source.storage,Some(&target.storage),plan)?;
    let mut maximum=BTreeMap::<LayerStackId,u64>::new();
    for (project,root) in plan.roots(){
        let tree=source.read_tree(root)?;
        let maximum=maximum.entry(project).or_default();
        *maximum=(*maximum).max(tree.values().map(|e|e.serial).max().unwrap_or(0));
        let mut hints=Vec::new();
        for (name,entry) in &tree{
            if name.is_empty(){continue;}
            let (parent,basename)=name.rsplit_once('/').unwrap_or(("",name.as_str()));
            hints.push(BindingHint{child:entry.serial,parent:tree[parent].serial,name:basename.as_bytes().to_vec()});
        }
        // The upstream allocator must own serials before it accepts binding
        // hints for a new allocation scope.
        if existing.contains(&project){for batch in hints.chunks(4096){target.history().record_bindings(batch)?;}}
    }
    for (id,stack) in &plan.projects{
        if existing.contains(id){continue;}
        let count=maximum[id];
        if count==0{return Err(fail("missing archive inode root"));}
        target.history().reserve_inodes(&ReserveRequest{scope:stack.scope,count})?;
        let genesis=&plan.genesis[id];
        let restored=target.history().initialize_layerstack(&StackInitialization{
            stack:*id,name:stack.name.clone(),scope:stack.scope,profile:stack.profile,genesis_root:genesis.root,logical:genesis.logical,
        })?;
        if restored!=*stack{return Err(fail("archive genesis identity mismatch"));}
    }
    for (project,root) in plan.roots(){
        if existing.contains(&project){continue;}
        let tree=source.read_tree(root)?;let mut hints=Vec::new();
        for (name,entry) in &tree{
            if name.is_empty(){continue;}
            let (parent,basename)=name.rsplit_once('/').unwrap_or(("",name.as_str()));
            hints.push(BindingHint{child:entry.serial,parent:tree[parent].serial,name:basename.as_bytes().to_vec()});
        }
        for batch in hints.chunks(4096){target.history().record_bindings(batch)?;}
    }
    let mut branches:BTreeSet<_>=plan.branches.keys().copied().collect();
    let mut commits:BTreeSet<_>=plan.commits.keys().copied().collect();
    while !branches.is_empty() || !commits.is_empty(){
        let mut progress=false;
        for id in branches.clone(){
            let branch=&plan.branches[&id];
            if target.history().branch_any(id)?.is_some(){branches.remove(&id);progress=true;continue;}
            let source=branch.forked_from.unwrap_or(NodeId::Layer(branch.base_layer));
            if !node_exists(target.history(),source)?{continue;}
            let snapshot=target.history().fork(&ForkRequest{stack:branch.stack,branch:id,name:branch.name.clone(),source:fork_source(target.history(),source)?})?;
            if head(&snapshot)!=source{return Err(fail("archive branch replay mismatch"));}
            branches.remove(&id);progress=true;
        }
        for id in commits.clone(){
            let record=&plan.commits[&id];
            if target.history().commit(id)?.is_some(){commits.remove(&id);progress=true;continue;}
            let branch=record.meta.branch.ok_or_else(||fail("archive Commit origin missing"))?;
            let Some(snapshot)=target.history().branch_snapshot(branch)? else{continue;};
            let expected=record.parent.map(NodeId::Commit).unwrap_or(NodeId::Layer(record.base_layer));
            if head(&snapshot)!=expected{continue;}
            let request=CommitRequest{
                branch,expected_head:record.parent,expected_base:record.base_layer,expected_root:snapshot.effective_root,
                candidate_root:record.root,profile:snapshot.profile,scope:snapshot.scope,second_parent:record.second_parent,
                meta:record.meta.clone(),force:false,required_head:Some(expected),
            };
            match target.handles.history.import_commit_at(&request,record.meta.time_ms)?{
                CommitOutcome::Committed{record:restored,..} if *restored==*record=>{},
                _=>return Err(fail("archive historical Commit identity mismatch")),
            }
            commits.remove(&id);progress=true;
        }
        if !progress{return Err(fail("archive history cannot be replayed without overwriting a branch"));}
    }
    Ok(())
}

fn verify_exact(store:&Bridge,refs:&[Reference])->Result<Plan>{
    let plan=Plan::collect(store,refs)?;
    let mut stacks=BTreeSet::new();let mut cursor=None;
    loop{
        let page=store.history().layer_stacks(&Page{cursor,limit:128})?;
        for record in page.records{stacks.insert(record.id);}
        cursor=page.continuation;
        if cursor.is_none(){break;}
    }
    if stacks!=plan.projects.keys().copied().collect(){return Err(fail("archive contains unrelated projects"));}
    let mut branches=BTreeSet::new();
    for project in stacks{let mut cursor=None;loop{
        let page=store.history().branches(project,&Page{cursor,limit:128})?;
        for record in page.records{branches.insert(record.id);}
        cursor=page.continuation;if cursor.is_none(){break;}
    }}
    if branches!=plan.branches.keys().copied().collect(){return Err(fail("archive contains unrelated branches"));}
    let logical=plan.genesis.values().try_fold(0u64,|sum,r|sum.checked_add(r.logical).ok_or_else(||fail("archive logical overflow")))?;
    let logical=plan.commits.values().try_fold(logical,|sum,r|sum.checked_add(r.meta.statistics.logical).ok_or_else(||fail("archive logical overflow")))?;
    let stats=store.history().statistics()?;
    if stats.logical!=logical || stats.canonical!=objects(&store.storage,None,&plan)?{
        return Err(fail("archive contains unrelated data or invalid totals"));
    }
    let mut failed=false;
    store.handles.verify(None,Options::default(),&mut |observation|{
        if matches!(observation.outcome,Outcome::Fail|Outcome::Unknown){failed=true;}
    })?;
    if failed{return Err(fail("LayerFS archive integrity audit failed"));}
    Ok(plan)
}

struct Scratch(PathBuf);
impl Scratch{
    fn new(parent:&Path)->Result<Self>{
        let mut random=[0;16];getrandom::fill(&mut random).map_err(|_|fail("system randomness unavailable"))?;
        let path=parent.join(format!("transfer-{}",hex::encode(random)));
        #[cfg(unix)]{
            use std::os::unix::fs::DirBuilderExt;
            fs::DirBuilder::new().mode(0o700).create(&path)?;
        }
        #[cfg(windows)] fs::create_dir(&path)?;
        Ok(Self(path))
    }
    fn restore(parent:&Path)->Result<Self>{
        // A killed restore can leave only this private staging directory. The
        // Store-wide bridge lock is already held, so no other invocation can
        // be using it. Never remove an unverified or redirected directory.
        let path=parent.join("restore-work");
        match fs::symlink_metadata(&path){
            Ok(_)=>{
                crate::private_store(&path,false)?;
                fs::remove_dir_all(&path)?;
            },
            Err(error) if error.kind()==io::ErrorKind::NotFound=>{},
            Err(error)=>return Err(error.into()),
        }
        #[cfg(unix)]{
            use std::os::unix::fs::DirBuilderExt;
            fs::DirBuilder::new().mode(0o700).create(&path)?;
        }
        #[cfg(windows)] fs::create_dir(&path)?;
        Ok(Self(path))
    }
}
impl Drop for Scratch{fn drop(&mut self){let _=fs::remove_dir_all(&self.0);}}
fn sorted_refs(request:&Request)->Result<Vec<Reference>>{
    let mut refs=required(&request.roots,"roots")?.clone();
    refs.sort();refs.dedup();Ok(refs)
}
fn unpack(input:&Path,scratch:&Path,refs:&[Reference])->Result<()>{
    let mut archive=tar::Archive::new(File::open(input)?);let mut seen=BTreeSet::new();
    for item in archive.entries()?{
        let mut item=item?;let name=std::str::from_utf8(&item.path_bytes())?.to_owned();
        if !matches!(name.as_str(),"store.sqlite"|"identity.json"|"roots.json") || !item.header().entry_type().is_file() ||
            !seen.insert(name.clone()) {return Err(fail("invalid LayerFS backup member"));}
        if name!="store.sqlite" && item.size()>16*1024*1024{return Err(fail("backup metadata limit"));}
        let mut output=OpenOptions::new().create_new(true).write(true).open(scratch.join(name))?;
        let bytes=io::copy(&mut item,&mut output)?;
        if bytes!=item.size(){return Err(fail("backup member is truncated"));}output.sync_all()?;
    }
    if seen.len()!=3{return Err(fail("backup members missing"));}
    let actual:Vec<Reference>=serde_json::from_reader(File::open(scratch.join("roots.json"))?)?;
    if actual!=refs{return Err(fail("backup exact references mismatch"));}
    Ok(())
}
pub fn execute(store:&Bridge,request:&Request)->Result<Value>{
    let refs=sorted_refs(request)?;
    let scratch=Scratch::new(&request.store)?;
    match request.op.as_str(){
        "backup"=>{
            let plan=Plan::collect(store,&refs)?;
            let target=Bridge::open(&scratch.0,true)?;
            copy(store,&target,&plan)?;
            verify_exact(&target,&refs)?;
            let Bridge{handles,storage,_lock}=target;
            drop(storage);handles.seal()?;drop(_lock);
            let manifest=File::create(scratch.0.join("roots.json"))?;
            serde_json::to_writer(&manifest,&refs)?;manifest.sync_all()?;
            let output=required(&request.output,"output")?;
            let mut tar=tar::Builder::new(OpenOptions::new().create_new(true).write(true).open(output)?);
            for name in ["store.sqlite","identity.json","roots.json"]{
                let mut file=File::open(scratch.0.join(name))?;
                let mut header=tar::Header::new_ustar();header.set_mode(0o600);header.set_uid(0);header.set_gid(0);header.set_mtime(0);
                header.set_size(file.metadata()?.len());tar.append_data(&mut header,name,&mut file)?;
            }
            tar.finish()?;tar.into_inner()?.sync_all()?;
        },
        "verify-backup"=>{
            unpack(required(&request.input,"input")?,&scratch.0,&refs)?;
            let source=Bridge::open(&scratch.0,false)?;
            verify_exact(&source,&refs)?;
        },
        _=>return Err(fail("unknown backup operation")),
    }
    Ok(json!({"ok":true,"references":refs.len()}))
}

/// Publish a scoped restore as one atomic Store-file replacement. History's
/// individual commits use independent SQLite transactions; replaying directly
/// into the live Store can strand an incomplete allocation scope after a kill.
/// An explicit archive restore is the only operation that copies the sealed
/// database. Keep the live Store lock across sealing, replay and publication.
pub fn restore(store:Bridge,request:&Request)->Result<Value>{
    let Bridge{handles,storage,_lock}=store;
    let refs=sorted_refs(request)?;
    let work=Scratch::restore(&request.store)?;
    let incoming=Scratch::new(&work.0)?;
    unpack(required(&request.input,"input")?,&incoming.0,&refs)?;
    let source=Bridge::open(&incoming.0,false)?;
    let plan=verify_exact(&source,&refs)?;

    drop(storage);
    let sealed=handles.seal()?;
    let candidate=Scratch::new(&work.0)?;
    let database=candidate.0.join("store.sqlite");
    fs::copy(&sealed.path,&database)?;
    fs::copy(request.store.join("identity.json"),candidate.0.join("identity.json"))?;
    let staged=Bridge::open(&candidate.0,false)?;
    copy(&source,&staged,&plan)?;
    let actual=Plan::collect(&staged,&refs)?;
    objects(&staged.storage,None,&actual)?;
    let Bridge{handles,storage,_lock:staged_lock}=staged;
    drop(storage);
    let completed=handles.seal()?;
    drop(staged_lock);
    OpenOptions::new().read(true).write(true).open(&completed.path)?.sync_all()?;
    crate::native::replace_file(&completed.path,&sealed.path)?;
    Ok(json!({"ok":true,"references":refs.len()}))
}
