//! Termux PRoot's pinned link2symlink representation. This adapter is used
//! only by the trusted host while every tracee is stopped.
#![cfg(target_os="android")]
use crate::{fail,Result};
use std::{collections::{BTreeMap,BTreeSet},fs,os::unix::fs::MetadataExt,path::{Path,PathBuf}};

pub type Row=(String,PathBuf,fs::Metadata);
pub struct Chain{
    pub intermediate:PathBuf,
    pub payload:PathBuf,
    pub aliases:Vec<String>,
}
pub struct Logical{
    pub entries:Vec<Row>,
    pub chains:Vec<Chain>,
}

fn intermediate(name:&str)->bool{
    let bytes=name.as_bytes();
    name.starts_with(".l2s.") && bytes.len()>=9 && bytes[bytes.len()-4..].iter().all(|b|b.is_ascii_digit())
}
fn final_name(name:&str)->Option<(&str,usize)>{
    let (prefix,count)=name.rsplit_once('.')?;
    if !intermediate(prefix) || count.len()<4 || count.len()>9 || (count.len()>4 && count.starts_with('0')) ||
        !count.bytes().all(|b|b.is_ascii_digit()){return None;}
    let count=count.parse::<usize>().ok()?;
    (count>0).then_some((prefix,count))
}
fn relative_target(root:&Path,target:&Path)->Result<String>{
    if !target.is_absolute() || target.components().any(|component|matches!(component,std::path::Component::ParentDir|std::path::Component::CurDir)){
        return Err(fail("invalid PRoot hardlink target"));
    }
    let canonical=root.canonicalize()?;
    let alternate=if let Ok(rest)=canonical.strip_prefix("/data/user/0"){Path::new("/data/data").join(rest)}
        else if let Ok(rest)=canonical.strip_prefix("/data/data"){Path::new("/data/user/0").join(rest)}
        else{canonical.clone()};
    let relative=target.strip_prefix(root).or_else(|_|target.strip_prefix(&canonical))
        .or_else(|_|target.strip_prefix(&alternate)).map_err(|_|fail("PRoot hardlink leaves workspace"))?;
    let text=relative.to_str().ok_or_else(||fail("invalid PRoot hardlink path"))?;
    let relative=crate::tree::path(text)?;
    if relative.is_empty() || relative.contains('/') {return Err(fail("PRoot hardlink backing is outside workspace root"));}
    // Check each actual parent without dereferencing a symlink. Canonical
    // data/data and data/user/0 are accepted only for this exact workspace.
    crate::native::safe_path(root,&relative)?;
    Ok(relative)
}
pub fn decode(root:&Path,rows:Vec<Row>)->Result<Logical>{
    let owner=fs::symlink_metadata(root)?.uid();
    let raw:BTreeMap<_,_>=rows.into_iter().map(|(name,path,meta)|(name,(path,meta))).collect();
    let mut chains=BTreeMap::<String,(String,usize,Vec<String>)>::new();
    let mut hidden=BTreeSet::new();
    for (name,(path,meta)) in &raw{
        if !meta.file_type().is_symlink(){continue;}
        let basename=name.rsplit('/').next().unwrap_or(name);
        if intermediate(basename){continue;}
        let target=fs::read_link(path)?;
        let Some(basename)=target.file_name().and_then(|name|name.to_str())else{continue;};
        if !target.is_absolute() || !intermediate(basename){continue;}
        let link=relative_target(root,&target)?;
        let (link_path,link_meta)=raw.get(&link).ok_or_else(||fail("missing PRoot hardlink intermediate"))?;
        if !link_meta.file_type().is_symlink() || link_meta.uid()!=owner{return Err(fail("invalid PRoot hardlink intermediate"));}
        let final_target=fs::read_link(link_path)?;
        let final_relative=relative_target(root,&final_target)?;
        let final_component=final_relative.rsplit('/').next().unwrap_or("");
        let (prefix,count)=final_name(final_component).ok_or_else(||fail("invalid PRoot hardlink count"))?;
        if prefix!=basename || Path::new(&link).parent()!=Path::new(&final_relative).parent(){
            return Err(fail("PRoot hardlink chain is not co-located"));
        }
        let (_,payload)=raw.get(&final_relative).ok_or_else(||fail("missing PRoot hardlink payload"))?;
        if !payload.is_file() || payload.uid()!=owner || payload.nlink()!=1{
            return Err(fail("invalid PRoot hardlink payload"));
        }
        let chain=chains.entry(link.clone()).or_insert((final_relative.clone(),count,Vec::new()));
        if chain.0!=final_relative || chain.1!=count{return Err(fail("conflicting PRoot hardlink chain"));}
        chain.2.push(name.clone());hidden.insert(link);hidden.insert(final_relative);
    }
    let mut alias_targets=BTreeMap::new();let mut decoded=Vec::new();
    for (link,(payload,count,aliases)) in chains{
        if aliases.len()!=count{return Err(fail("PRoot hardlink alias count mismatch"));}
        for alias in &aliases{if alias_targets.insert(alias.clone(),payload.clone()).is_some(){return Err(fail("duplicate PRoot alias"));}}
        decoded.push(Chain{intermediate:raw[&link].0.clone(),payload:raw[&payload].0.clone(),aliases});
    }
    let mut entries=Vec::new();
    for (name,(physical,meta)) in &raw{
        if hidden.contains(name){continue;}
        let basename=name.rsplit('/').next().unwrap_or(name);
        // A reserved-looking broken chain cannot become an ordinary snapshot
        // file by accident. The live data and previous Commit remain intact.
        if (intermediate(basename)&&meta.file_type().is_symlink()) || final_name(basename).is_some(){
            return Err(fail("orphan or ambiguous PRoot hardlink backing"));
        }
        if let Some(payload)=alias_targets.get(name){
            let target=&raw[payload];
            entries.push((name.clone(),target.0.clone(),target.1.clone()));
        }else{entries.push((name.clone(),physical.clone(),meta.clone()));}
    }
    Ok(Logical{entries,chains:decoded})
}
pub fn names(root:&Path,count:usize)->Result<(PathBuf,PathBuf)>{
    if count<2 || count>999_999_999{return Err(fail("unsupported PRoot hardlink count"));}
    let mut random=[0;16];getrandom::fill(&mut random).map_err(|_|fail("system randomness unavailable"))?;
    let intermediate=format!(".l2s.minirp{}0001",hex::encode(random));
    let final_name=format!("{intermediate}.{count:04}");
    let root=root.canonicalize()?;
    Ok((root.join(intermediate),root.join(final_name)))
}

#[derive(serde::Serialize,serde::Deserialize)]
#[serde(deny_unknown_fields)]
struct Pending{
    intermediate:String,payload:String,aliases:Vec<String>,
}
#[derive(serde::Serialize,serde::Deserialize)]
#[serde(deny_unknown_fields)]
struct State{root:String,revision:String,pending:Vec<Pending>}
pub struct Journal{file:PathBuf,state:State}
impl Journal{
    pub fn recover(file:&Path,root:&Path,revision:&str)->Result<Self>{
        use layerfs_content::ObjectId;
        use std::os::unix::ffi::OsStrExt;
        let root_id=hex::encode(ObjectId::for_bytes(root.canonicalize()?.as_os_str().as_bytes()).as_bytes());
        let state=match fs::File::open(file){
            Ok(file)=>serde_json::from_reader::<_,State>(file)?,
            Err(error) if error.kind()==std::io::ErrorKind::NotFound=>State{root:root_id.clone(),revision:revision.to_owned(),pending:Vec::new()},
            Err(error)=>return Err(error.into()),
        };
        if state.root!=root_id || state.revision!=revision{return Err(fail("another workspace materialization is incomplete"));}
        for pending in &state.pending{
            let intermediate=crate::native::safe_path(root,&pending.intermediate)?;
            let payload=crate::native::safe_path(root,&pending.payload)?;
            if !pending.intermediate.starts_with(".l2s.minirp") || pending.intermediate.contains('/') ||
                final_name(&pending.payload).map(|(prefix,_)|prefix)!=Some(pending.intermediate.as_str()){
                return Err(fail("invalid private apply journal"));
            }
            for alias in &pending.aliases{
                let path=match crate::native::safe_path(root,alias){
                    Ok(path)=>path,
                    Err(error) if error.downcast_ref::<std::io::Error>().is_some_and(|e|e.kind()==std::io::ErrorKind::NotFound)=>continue,
                    Err(error)=>return Err(error),
                };
                if fs::symlink_metadata(&path).is_ok() &&
                    fs::read_link(&path).ok().is_some_and(|target|relative_target(root,&target).ok().as_deref()==Some(pending.intermediate.as_str())){
                    fs::remove_file(path)?;
                }
            }
            match fs::symlink_metadata(&intermediate){
                Ok(meta) if meta.file_type().is_symlink() &&
                    relative_target(root,&fs::read_link(&intermediate)?).ok().as_deref()==Some(pending.payload.as_str())=>fs::remove_file(&intermediate)?,
                Ok(_)=>return Err(fail("changed private hardlink intermediate")),
                Err(e) if e.kind()==std::io::ErrorKind::NotFound=>{},
                Err(e)=>return Err(e.into()),
            }
            match fs::symlink_metadata(&payload){
                Ok(meta) if meta.is_file() && meta.nlink()==1 && meta.uid()==fs::symlink_metadata(root)?.uid()=>fs::remove_file(&payload)?,
                Ok(_)=>return Err(fail("changed private hardlink payload")),
                Err(e) if e.kind()==std::io::ErrorKind::NotFound=>{},
                Err(e)=>return Err(e.into()),
            }
        }
        let mut journal=Self{file:file.to_owned(),state};
        journal.state.pending.clear();
        journal.write()?;
        Ok(journal)
    }
    fn write(&self)->Result<()>{
        use std::os::unix::fs::OpenOptionsExt;
        let mut random=[0;16];getrandom::fill(&mut random).map_err(|_|fail("system randomness unavailable"))?;
        let temp=self.file.with_extension(hex::encode(random));
        let file=fs::OpenOptions::new().create_new(true).write(true).mode(0o600).open(&temp)?;
        serde_json::to_writer(&file,&self.state)?;file.sync_all()?;drop(file);
        fs::rename(temp,&self.file)?;
        fs::File::open(self.file.parent().ok_or_else(||fail("missing journal parent"))?)?.sync_all()?;
        Ok(())
    }
    pub fn record(&mut self,intermediate:&Path,payload:&Path,aliases:Vec<String>)->Result<()>{
        let name=|path:&Path|->Result<String>{Ok(path.file_name().and_then(|n|n.to_str()).ok_or_else(||fail("invalid hardlink name"))?.to_owned())};
        self.state.pending.push(Pending{intermediate:name(intermediate)?,payload:name(payload)?,aliases});
        self.write()
    }
    pub fn finish(self)->Result<()>{fs::remove_file(&self.file)?;Ok(())}
}
