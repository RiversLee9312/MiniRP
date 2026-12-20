//! Native persistent POSIX working trees. The private index accelerates scans;
//! immutable file roots, metadata and history remain exclusively in LayerFS.
use crate::{archive::Imported, fail, tree::{self, Entry, LinuxMetadata, Tree}, Result};
use filetime::FileTime;
use layerfs_content::{construct_stream, FileView, ObjectId, AuthenticatedObjects,
    filesystem::{name::symlink::SymlinkTarget, tree::attribute::PortableMetadata},
    object::inode_leaf::InodeKind};
use layerfs_storage::Storage;
use layerfs_telemetry::timer::Timing;
use serde::{Deserialize,Serialize};
use std::{
    collections::{BTreeMap,BTreeSet},
    fs::{self,File,OpenOptions},
    io::{self,Seek,SeekFrom,Read},
    path::{Path,PathBuf},
};
#[cfg(unix)]
use std::os::unix::{ffi::{OsStrExt,OsStringExt},fs::{MetadataExt,OpenOptionsExt,PermissionsExt,symlink}};
#[cfg(windows)]
use std::os::windows::{fs::{MetadataExt,OpenOptionsExt},ffi::OsStrExt};

#[derive(Clone,Copy,Eq,PartialEq)]
pub enum TreeFormat { Posix,Mapped,#[cfg(target_os="android")] ProotLinks }
impl TreeFormat{
    fn mapped(self)->bool{self==Self::Mapped}
    fn proot(self)->bool{
        #[cfg(target_os="android")] {self==Self::ProotLinks}
        #[cfg(not(target_os="android"))] {false}
    }
}

#[derive(Clone,Debug,Eq,PartialEq,Serialize,Deserialize)]
pub(crate) struct Stamp {
    pub dev:u64, pub ino:u64, pub size:u64, pub links:u64, pub mode:u32,
    pub mtime:i64, pub mtime_ns:i64, pub ctime:i64, pub ctime_ns:i64,
    pub uid:u32, pub gid:u32,
}
impl Stamp {
    fn of(path:&Path,meta:&fs::Metadata)->Result<Self> {
        #[cfg(unix)] {
            let _=path;
            Ok(Self { dev:meta.dev(),ino:meta.ino(),size:meta.len(),links:meta.nlink(),mode:meta.mode(),
            mtime:meta.mtime(),mtime_ns:meta.mtime_nsec(),ctime:meta.ctime(),ctime_ns:meta.ctime_nsec(),uid:meta.uid(),gid:meta.gid() })
        }
        #[cfg(windows)]{crate::windows::stamp(path,meta)}
    }
    fn directory(&self)->bool{
        // Stamp mode always uses Linux mode bits on both implementations.
        self.mode&0o170000==0o040000
    }
}

#[derive(Serialize,Deserialize)]
pub struct Index {
    revision:String,
    root:String,
    stamps:BTreeMap<String,Stamp>,
}
impl Index {
    fn root_id(root:&Path)->Result<String> {
        let root=root.canonicalize()?;
        #[cfg(unix)]
        let bytes=root.as_os_str().as_bytes().to_vec();
        #[cfg(windows)]
        let bytes=root.as_os_str().encode_wide().flat_map(u16::to_le_bytes).collect::<Vec<_>>();
        Ok(hex::encode(ObjectId::for_bytes(&bytes).as_bytes()))
    }
    pub fn load(file:&Path,root:&Path,revision:&str)->Result<Option<Self>> {
        let file=match File::open(file) {
            Ok(file)=>file,
            Err(error) if error.kind()==io::ErrorKind::NotFound=>return Ok(None),
            Err(error)=>return Err(error.into()),
        };
        let index:Self=serde_json::from_reader(file)?;
        if index.root!=Self::root_id(root)? || index.revision!=revision { return Ok(None); }
        Ok(Some(index))
    }
    pub fn write(mut self,file:&Path,revision:&str)->Result<()> {
        self.revision=revision.to_owned();
        let mut random=[0;16];getrandom::fill(&mut random).map_err(|_|fail("system randomness unavailable"))?;
        let tmp=file.with_extension(format!("new-{}",hex::encode(random)));
        let out=create_file(&tmp)?;
        serde_json::to_writer(&out,&self)?;
        out.sync_all()?;
        drop(out);
        replace_file(&tmp,file)?;
        Ok(())
    }
}

fn kind(path:&Path,meta:&fs::Metadata,mapped:bool)->Result<InodeKind> {
    if mapped {
        return match virtfs_u32(path,"mode")? & 0o170000 {
            0o040000 if meta.is_dir()=>Ok(InodeKind::Directory),
            0o100000 if meta.is_file()=>Ok(InodeKind::RegularFile),
            0o120000 if meta.is_file()=>Ok(InodeKind::Symlink),
            _=>Err(fail("invalid mapped virtual inode")),
        };
    }
    if meta.is_dir(){ Ok(InodeKind::Directory) }
    else if meta.is_file(){ Ok(InodeKind::RegularFile) }
    else if meta.file_type().is_symlink(){ Ok(InodeKind::Symlink) }
    else { Err(fail("unsupported workspace inode")) }
}
fn time_text(secs:i64,nanos:i64)->String {
    if nanos==0 { secs.to_string() }
    else if secs>=0 { format!("{secs}.{nanos:09}") }
    else { format!("-{}.{:09}",-(secs+1),1_000_000_000-nanos) }
}
fn parse_time(text:&str)->Result<FileTime> {
    let negative=text.starts_with('-');
    let (whole,fraction)=text.trim_start_matches('-').split_once('.').unwrap_or((text.trim_start_matches('-'),""));
    if fraction.len()>9 || whole.is_empty() || !whole.bytes().chain(fraction.bytes()).all(|b|b.is_ascii_digit()) {
        return Err(fail("invalid stored atime"));
    }
    let whole:i64=whole.parse()?;
    let nano=if fraction.is_empty(){0}else{fraction.parse::<u32>()?*10_u32.pow((9-fraction.len()) as u32)};
    Ok(if negative && nano>0 {FileTime::from_unix_time(-whole-1,1_000_000_000-nano)}
       else {FileTime::from_unix_time(if negative{-whole}else{whole},nano)})
}

fn virtfs_u32(path:&Path,key:&str)->Result<u32>{
    let value=get_attr(path,&format!("user.virtfs.{key}"))?.ok_or_else(||fail("missing virtual inode metadata"))?;
    // QEMU's official Darwin mapped-xattr backend stores native mode_t
    // (16 bits), while uid/gid remain 32-bit. Linux and MiniRP's Windows
    // backend use the complete 32-bit mode representation.
    #[cfg(target_os="macos")]
    if key == "mode" {
        return Ok(u32::from(u16::from_le_bytes(value.try_into().map_err(|_|fail("invalid Darwin virtual mode"))?)));
    }
    Ok(u32::from_le_bytes(value.try_into().map_err(|_|fail("invalid virtual inode metadata"))?))
}
fn xattrs(path:&Path,mapped:bool)->Result<BTreeMap<String,Vec<u8>>> {
    let mut result=BTreeMap::new();
    for name in list_attrs(path)? {
        // SELinux labeling belongs to the physical Android sandbox, not the
        // guest snapshot. Never restore it or privilege-bearing attributes.
        if name=="security.selinux" { continue; }
        if mapped && name.starts_with("user.virtfs."){
            if !matches!(name.as_str(),"user.virtfs.uid"|"user.virtfs.gid"|"user.virtfs.mode"|"user.virtfs.rdev"){return Err(fail("unknown virtual inode metadata"));}
            continue;
        }
        if !name.starts_with("user.") { return Err(fail("unsupported workspace extended attribute")); }
        let value=get_attr(path,&name)?.ok_or_else(||fail("extended attribute disappeared"))?;
        result.insert(name,value);
    }
    Ok(result)
}
#[cfg(unix)]
fn list_attrs(path:&Path)->Result<Vec<String>>{
    xattr::list(path)?.map(|name|name.into_string().map_err(|_|fail("non-UTF8 extended attribute"))).collect()
}
#[cfg(windows)]
fn list_attrs(path:&Path)->Result<Vec<String>>{crate::windows::list_attrs(path)}
#[cfg(unix)]
fn get_attr(path:&Path,name:&str)->Result<Option<Vec<u8>>>{Ok(xattr::get(path,name)?)}
#[cfg(windows)]
fn get_attr(path:&Path,name:&str)->Result<Option<Vec<u8>>>{crate::windows::get_attr(path,name)}
#[cfg(unix)]
fn set_attr(path:&Path,name:&str,value:&[u8])->Result<()>{Ok(xattr::set(path,name,value)?)}
#[cfg(windows)]
fn set_attr(path:&Path,name:&str,value:&[u8])->Result<()>{crate::windows::set_attr(path,name,value)}
#[cfg(unix)]
fn remove_attr(path:&Path,name:&str)->Result<()>{Ok(xattr::remove(path,name)?)}
#[cfg(windows)]
fn remove_attr(path:&Path,name:&str)->Result<()>{crate::windows::remove_attr(path,name)}

fn reparse(meta:&fs::Metadata)->bool{
    #[cfg(unix)] {meta.file_type().is_symlink()}
    #[cfg(windows)] {meta.file_attributes()&0x400!=0}
}
fn create_file(path:&Path)->Result<File>{
    let mut options=OpenOptions::new(); options.write(true).create_new(true);
    #[cfg(unix)] options.mode(0o600);
    #[cfg(windows)] options.custom_flags(0x00200000);
    Ok(options.open(path)?)
}
pub(crate) fn replace_file(from:&Path,to:&Path)->Result<()>{
    #[cfg(unix)]{
        fs::rename(from,to)?;
        File::open(to.parent().ok_or_else(||fail("file parent missing"))?)?.sync_all()?;
        Ok(())
    }
    #[cfg(windows)]{crate::windows::replace_file(from,to)}
}

fn open_file(path:&Path)->Result<File> {
    #[cfg(unix)]
    {
    let mut flags=libc::O_NOFOLLOW|libc::O_CLOEXEC;
    #[cfg(any(target_os="linux",target_os="android"))] { flags|=libc::O_NOATIME; }
    Ok(OpenOptions::new().read(true).custom_flags(flags).open(path)?)
    }
    #[cfg(windows)] {crate::windows::open_file(path,false)}
}
#[cfg(unix)]
fn sparse(file:&File,meta:&fs::Metadata)->Result<Option<Vec<(u64,u64)>>> {
    use std::os::fd::AsRawFd;
    if meta.len()==0 || meta.blocks().saturating_mul(512)>=meta.len() { return Ok(None); }
    let mut offset=0;
    let mut extents=Vec::new();
    while offset<meta.len() {
        let data=unsafe{libc::lseek(file.as_raw_fd(),offset as libc::off_t,libc::SEEK_DATA)};
        if data<0 {
            let error=io::Error::last_os_error();
            if error.raw_os_error()==Some(libc::ENXIO){break}
            return Err(error.into());
        }
        let hole=unsafe{libc::lseek(file.as_raw_fd(),data,libc::SEEK_HOLE)};
        if hole<0{return Err(io::Error::last_os_error().into());}
        let (data,hole)=(data as u64,(hole as u64).min(meta.len()));
        if hole<=data || data<offset {return Err(fail("invalid sparse extent"));}
        extents.push((data,hole-data));offset=hole;
    }
    // GNU tar's zero-length terminal extent preserves a trailing hole.
    if offset<meta.len(){extents.push((meta.len(),0));}
    Ok(Some(extents))
}
#[cfg(windows)]
fn sparse(file:&File,meta:&fs::Metadata)->Result<Option<Vec<(u64,u64)>>>{crate::windows::sparse(file,meta)}

fn metadata(path:&Path,meta:&fs::Metadata,mapped:bool)->Result<(PortableMetadata,LinuxMetadata)> {
    #[cfg(target_os="android")]
    let (uid,gid)=(1000,1000);
    #[cfg(all(unix,not(target_os="android")))]
    let (uid,gid)=(u64::from(meta.uid()),u64::from(meta.gid()));
    #[cfg(windows)]
    let (uid,gid)=(1000,1000);
    let stamp=Stamp::of(path,meta)?;
    #[cfg(unix)]
    let atime=(meta.atime(),meta.atime_nsec());
    #[cfg(windows)]
    let atime=crate::windows::posix_time(meta.last_access_time());
    let (uid,gid,mode)=if mapped{
        let rdev=get_attr(path,"user.virtfs.rdev")?;
        let rdev_size = if cfg!(target_os="macos") {4} else {8};
        if rdev.as_deref().is_some_and(|value|value.len()!=rdev_size || value.iter().any(|byte|*byte!=0)){return Err(fail("unsupported virtual device"));}
        (u64::from(virtfs_u32(path,"uid")?),u64::from(virtfs_u32(path,"gid")?),virtfs_u32(path,"mode")?&0o7777)
    }else{(uid,gid,stamp.mode&0o7777)};
    Ok((PortableMetadata{mode,mtime_seconds:stamp.mtime,mtime_nanoseconds:stamp.mtime_ns.try_into()?},
        LinuxMetadata{uid,gid,atime:Some(time_text(atime.0,atime.1)),xattrs:xattrs(path,mapped)?,sparse:None}))
}
fn walk(root:&Path)->Result<Vec<(String,PathBuf,fs::Metadata)>> {
    let root_meta=fs::symlink_metadata(root)?;
    if !root_meta.is_dir() || reparse(&root_meta) || !root.is_absolute(){return Err(fail("invalid working tree"));}
    let mut pending=vec![(String::new(),root.to_owned(),root_meta)];
    let mut entries=Vec::new();
    while let Some((relative,path,meta))=pending.pop(){
        if entries.len()>=1_000_000{return Err(fail("workspace entry limit"));}
        if reparse(&meta) {
            #[cfg(windows)] return Err(fail("working tree contains a reparse point"));
        }
        if meta.is_dir(){
            #[cfg(unix)] {
            use nix::{dir::Dir,fcntl::OFlag,sys::stat::Mode};
            let flags=OFlag::O_RDONLY|OFlag::O_DIRECTORY|OFlag::O_NOFOLLOW|OFlag::O_CLOEXEC;
            #[cfg(any(target_os="linux",target_os="android"))]
            let flags=flags|OFlag::O_NOATIME;
            let mut directory=Dir::open(&path,flags,Mode::empty())?;
            for child in directory.iter() {
                let child=child?;
                let name=child.file_name().to_str()?.to_owned();
                if name=="." || name==".."{continue;}
                let child_path=path.join(&name);
                let name=if relative.is_empty(){name}else{format!("{relative}/{name}")};
                let name=tree::path(&name)?;
                let meta=fs::symlink_metadata(&child_path)?;
                pending.push((name,child_path,meta));
            }
            }
            #[cfg(windows)] for child in fs::read_dir(&path)?{
                let child=child?;
                let name=child.file_name().into_string().map_err(|_|fail("non-UTF8 filename"))?;
                let relative=tree::path(&if relative.is_empty(){name}else{format!("{relative}/{name}")})?;
                let child_path=child.path();let meta=fs::symlink_metadata(&child_path)?;
                pending.push((relative,child_path,meta));
            }
        }
        entries.push((relative,path,meta));
    }
    entries.sort_by(|a,b|a.0.cmp(&b.0));
    Ok(entries)
}

fn logical_walk(root:&Path,format:TreeFormat)->Result<Vec<(String,PathBuf,fs::Metadata)>>{
    let rows=walk(root)?;
    #[cfg(target_os="android")]
    if format.proot(){return Ok(crate::proot_links::decode(root,rows)?.entries);}
    let _=format;
    Ok(rows)
}
fn stamps(root:&Path,format:TreeFormat)->Result<BTreeMap<String,Stamp>>{
    let rows=logical_walk(root,format)?;
    let mut aliases=BTreeMap::<PathBuf,u64>::new();
    if format.proot(){for (name,path,_) in &rows{if *path!=root.join(name){*aliases.entry(path.clone()).or_default()+=1;}}}
    rows.into_iter().map(|(name,path,meta)|{
        let mut stamp=Stamp::of(&path,&meta)?;
        if let Some(count)=aliases.get(&path){stamp.links=*count;}
        Ok((name,stamp))
    }).collect()
}
pub fn scan(storage:&Storage,root:&Path,old:&Tree,index:Option<&Index>,format:TreeFormat)->Result<(Imported,Index)> {
    let mapped=format.mapped();
    let mut tree=Tree::new();
    let mut stamps=BTreeMap::new();
    let mut group=BTreeMap::<(u64,u64),String>::new();
    let mut serials=BTreeSet::new();
    let mut links=BTreeMap::new();
    let mut files_read=0;
    let mut bytes_read=0;
    let rows=logical_walk(root,format)?;
    let mut alias_counts=BTreeMap::<PathBuf,u64>::new();
    if format.proot(){for (name,path,_) in &rows{if *path!=root.join(name){*alias_counts.entry(path.clone()).or_default()+=1;}}}
    for (name,path,meta) in rows {
        let kind=kind(&path,&meta,mapped)?;
        let physical_stamp=Stamp::of(&path,&meta)?;
        let mut stamp=physical_stamp.clone();
        if let Some(count)=alias_counts.get(&path){stamp.links=*count;}
        let identity=(stamp.dev,stamp.ino);
        if kind!=InodeKind::Directory {
            if let Some(primary)=group.get(&identity) {
                links.insert(name.clone(),primary.clone());
                stamps.insert(name,stamp);continue;
            }
            group.insert(identity,name.clone());
        }
        let previous=old.get(&name).filter(|entry|entry.kind==kind);
        let cached=index.and_then(|i|i.stamps.get(&name)).is_some_and(|prior|prior==&stamp);
        let serial=previous.filter(|entry|serials.insert(entry.serial)).map_or(0,|entry|entry.serial);
        let (mut portable,mut linux)=metadata(&path,&meta,mapped)?;
        if cached{
            if let Some(previous)=previous{
                // A materialized NTFS file has 100ns host timestamp
                // resolution. Its authenticated snapshot retains the exact
                // original nanoseconds as long as the native file identity
                // and ChangeTime prove that this entry was not edited.
                #[cfg(windows)]
                if portable.mode==previous.portable.mode && portable.mtime_seconds==previous.portable.mtime_seconds &&
                    portable.mtime_nanoseconds==previous.portable.mtime_nanoseconds/100*100{
                    portable=previous.portable;
                    linux.atime=previous.linux.atime.clone();
                }
                if previous.linux.atime.is_none() && linux.atime.as_deref()==Some(time_text(portable.mtime_seconds,i64::from(portable.mtime_nanoseconds)).as_str()){
                    linux.atime=None;
                }
            }
        }
        portable.validate(kind)?;
        let content=match kind{
            InodeKind::Directory=>None,
            InodeKind::Symlink if cached && previous.and_then(|entry|entry.content).is_some()=>previous.unwrap().content,
            InodeKind::Symlink=>{
                if mapped{
                    let mut target=Vec::new();open_file(&path)?.take(4097).read_to_end(&mut target)?;
                    Some(tree::symlink(storage,&target)?)
                }else{
                    #[cfg(unix)]{
                        let target=fs::read_link(&path)?;
                        Some(tree::symlink(storage,target.as_os_str().as_bytes())?)
                    }
                    #[cfg(windows)]{return Err(fail("unmapped Windows symlink"));}
                }
            },
            InodeKind::RegularFile if cached && previous.and_then(|p|p.content).is_some()=>{
                linux.sparse=previous.unwrap().linux.sparse.clone();
                previous.unwrap().content
            },
            InodeKind::RegularFile=>{
                let mut file=open_file(&path)?;
                if Stamp::of(&path,&file.metadata()?)?!=physical_stamp{return Err(fail("workspace changed during capture"));}
                linux.sparse=sparse(&file,&meta)?;
                file.seek(SeekFrom::Start(0))?;
                let save=storage.begin_save()?;
                let built={
                    let mut sink=save.sink();let policy=storage.policy().construction();
                    Timing::disabled("minirp.capture-file",|scope|construct_stream(policy,&policy.capacities(),&mut file,&mut sink,scope.child("content"))).0?
                };
                if Stamp::of(&path,&file.metadata()?)?!=physical_stamp || built.logical_len!=stamp.size{return Err(fail("workspace changed during capture"));}
                save.finish()?;
                files_read+=1;bytes_read+=stamp.size;
                Some(built.root)
            },
        };
        // Some host filesystems update access times on the administrative
        // read. Preserve the captured/frozen access time in the snapshot.
        tree.insert(name.clone(),Entry{serial,kind,portable,linux,content});
        stamps.insert(name,stamp);
    }
    // Refuse host aliases outside the workspace's private tree.
    let mut counts=BTreeMap::<(u64,u64),u64>::new();
    for stamp in stamps.values().filter(|s|!s.directory()){*counts.entry((stamp.dev,stamp.ino)).or_default()+=1;}
    for stamp in stamps.values().filter(|s|!s.directory()){
        if counts[&(stamp.dev,stamp.ino)]!=stamp.links{return Err(fail("hardlink leaves workspace"));}
    }
    Ok((Imported{tree,links,files_read,bytes_read},Index{revision:String::new(),root:Index::root_id(root)?,stamps}))
}

pub(crate) fn safe_path(root:&Path,name:&str)->Result<PathBuf> {
    let name=tree::path(name)?;
    let mut path=root.to_owned();
    let components:Vec<_>=name.split('/').filter(|s|!s.is_empty()).collect();
    #[cfg(windows)]
    for component in &components{validate_windows_name(component)?;}
    for component in components.iter().take(components.len().saturating_sub(1)){
        path.push(component);
        let meta=fs::symlink_metadata(&path)?;
        if !meta.is_dir() || reparse(&meta){return Err(fail("unsafe materialization ancestor"));}
    }
    if let Some(last)=components.last(){path.push(last);}
    Ok(path)
}
#[cfg(windows)]
fn validate_windows_name(name:&str)->Result<()>{
    if name.ends_with(['.',' ']) || name.chars().any(|ch|ch.is_control()||matches!(ch,':'|'<'|'>'|'"'|'|'|'?'|'*'|'\\')) {
        return Err(fail("workspace path cannot be represented on Windows"));
    }
    let stem=name.split('.').next().unwrap_or("").to_ascii_uppercase();
    if matches!(stem.as_str(),"CON"|"PRN"|"AUX"|"NUL") ||
        (stem.len()==4 && (stem.starts_with("COM")||stem.starts_with("LPT")) && stem.as_bytes()[3].is_ascii_digit()){
        return Err(fail("reserved Windows path"));
    }
    Ok(())
}
fn remove(path:&Path)->Result<()> {
    match fs::symlink_metadata(path){
        Ok(meta) if meta.is_dir() && !reparse(&meta)=>fs::remove_dir(path)?,
        Ok(_)=>fs::remove_file(path)?,
        Err(e) if e.kind()==io::ErrorKind::NotFound=>{},
        Err(e)=>return Err(e.into()),
    }
    Ok(())
}
fn apply_metadata(path:&Path,entry:&Entry,mapped:bool)->Result<()> {
    #[cfg(target_os="android")]
    if !mapped && (entry.linux.uid!=1000 || entry.linux.gid!=1000){return Err(fail("unsupported PRoot virtual owner"));}
    #[cfg(all(unix,not(target_os="android")))]
    {
        let meta=fs::symlink_metadata(path)?;
        if !mapped && (u64::from(meta.uid())!=entry.linux.uid || u64::from(meta.gid())!=entry.linux.gid){
            return Err(fail("native workspace owner cannot be restored"));
        }
    }
    for key in xattrs(path,mapped)?.keys(){
        if !entry.linux.xattrs.contains_key(key){remove_attr(path,key)?;}
    }
    for (key,value) in &entry.linux.xattrs{set_attr(path,key,value)?;}
    if mapped{
        let kind=match entry.kind{
            InodeKind::Directory=>0o040000,InodeKind::RegularFile=>0o100000,InodeKind::Symlink=>0o120000,
        };
        for (name,value) in [("uid",entry.linux.uid as u32),("gid",entry.linux.gid as u32),("mode",kind as u32|entry.portable.mode)]{
            let value = value.to_le_bytes();
            let width = if cfg!(target_os="macos") && name=="mode" {2} else {4};
            set_attr(path,&format!("user.virtfs.{name}"),&value[..width])?;
        }
        let rdev_size = if cfg!(target_os="macos") {4} else {8};
        set_attr(path,"user.virtfs.rdev",&[0;8][..rdev_size])?;
        #[cfg(unix)]
        fs::set_permissions(path,fs::Permissions::from_mode(if entry.kind==InodeKind::Directory{0o700}else{0o600}))?;
    }else if entry.kind!=InodeKind::Symlink {
        #[cfg(unix)] fs::set_permissions(path,fs::Permissions::from_mode(entry.portable.mode))?;
    }
    let mtime=FileTime::from_unix_time(entry.portable.mtime_seconds,entry.portable.mtime_nanoseconds);
    let atime=entry.linux.atime.as_deref().map(parse_time).transpose()?.unwrap_or(mtime);
    if entry.kind==InodeKind::Symlink && !mapped {filetime::set_symlink_file_times(path,atime,mtime)?;}
    else{filetime::set_file_times(path,atime,mtime)?;}
    Ok(())
}
fn write_file(reader:&dyn AuthenticatedObjects,path:&Path,temporary:&Path,entry:&Entry)->Result<u64>{
    let root=entry.content.ok_or_else(||fail("missing file object"))?;
    let view=Timing::disabled("minirp.materialize-open",|scope|FileView::open(reader,root,scope.child("file"))).0?;
    let mut random=[0;16];getrandom::fill(&mut random).map_err(|_|fail("system randomness unavailable"))?;
    let temp=temporary.join(format!(".minirp-transfer-{}",hex::encode(random)));
    let result=(||->Result<u64>{
        let mut file=create_file(&temp)?;
        let size=view.logical_len();
        let extents=entry.linux.sparse.clone().unwrap_or_else(||vec![(0,size)]);
        #[cfg(windows)]
        if entry.linux.sparse.is_some(){crate::windows::mark_sparse(&file)?;}
        let mut bytes=0;
        for (at,len) in extents{
            if at.checked_add(len).is_none_or(|end|end>size){return Err(fail("invalid stored sparse extent"));}
            file.seek(SeekFrom::Start(at))?;
            Timing::disabled("minirp.materialize-file",|scope|view.read_range(reader,at..at+len,&mut file,scope)).0?;
            bytes+=len;
        }
        file.set_len(size)?;
        file.sync_all()?;
        drop(file);
        replace_file(&temp,path)?;
        Ok(bytes)
    })();
    if result.is_err(){let _=fs::remove_file(&temp);}
    result
}

pub fn materialize(reader:&dyn AuthenticatedObjects,root:&Path,before:&Tree,after:&Tree,format:TreeFormat,index:&Path,revision:&str)->Result<(Index,u64,u64)>{
    let mapped=format.mapped();
    #[cfg(target_os="android")]
    let mut journal=if format.proot(){Some(crate::proot_links::Journal::recover(&index.with_extension("apply.json"),root,revision)?)}else{None};
    #[cfg(not(target_os="android"))] let _=(index,revision);
    let root_meta=fs::symlink_metadata(root)?;
    if !root_meta.is_dir() || reparse(&root_meta){return Err(fail("invalid working tree"));}
    let (mut changed,removed)=crate::archive::changed(before,after);
    if logical_walk(root,format)?.iter().any(|(name,_,_)|!after.contains_key(name)&&!before.contains_key(name)){
        return Err(fail("working tree has unrecognized entries"));
    }
    // Validate the shape before any mutation. Root authorization is decided
    // by the host and no guest process may run while this helper is active.
    #[cfg(windows)]{
        let mut folded=BTreeSet::new();
        for name in after.keys(){
            for component in name.split('/').filter(|c|!c.is_empty()){validate_windows_name(component)?;}
            if !folded.insert(name.to_uppercase()){return Err(fail("Windows working tree has case-colliding paths"));}
        }
        for entry in after.values() {
            let mut attributes = BTreeSet::new();
            for name in entry.linux.xattrs.keys() {
                if name.contains([':', '/', '\\', '\0']) ||
                    !attributes.insert(name.to_uppercase()) {
                    return Err(fail("Windows working tree has incompatible extended attribute names"));
                }
            }
        }
    }
    for entry in after.values(){
        #[cfg(target_os="android")]
        if !mapped && (entry.linux.uid!=1000 || entry.linux.gid!=1000){return Err(fail("unsupported PRoot virtual owner"));}
        entry.linux.validate()?;
    }
    #[cfg(target_os="android")]
    {
        let mut serials=BTreeSet::new();
        if !format.proot() && after.values().any(|entry|entry.kind!=InodeKind::Directory&&!serials.insert(entry.serial)){
            // Some ordinary Android app domains cannot create hardlinks even
            // within their own local filesystem. Check without editing the
            // desired workspace, then preserve the original revision if
            // this device cannot represent it.
            let parent=root.parent().ok_or_else(||fail("missing working tree parent"))?;
            let mut random=[0;16];getrandom::fill(&mut random).map_err(|_|fail("system randomness unavailable"))?;
            let source=parent.join(format!(".minirp-link-{}",hex::encode(random)));
            let alias=source.with_extension("alias");
            drop(create_file(&source)?);
            let linked=fs::hard_link(&source,&alias);
            if linked.is_ok(){fs::remove_file(&alias)?;}
            fs::remove_file(&source)?;
            if linked.is_err(){return Err(fail("Android application filesystem cannot restore hardlinks"));}
        }
    }
    #[cfg(target_os="android")]
    if format.proot(){
        let logical=crate::proot_links::decode(root,walk(root)?)?;
        for chain in logical.chains{
            if chain.aliases.iter().any(|alias|changed.contains(alias)||!after.contains_key(alias)){
                for alias in chain.aliases{
                    remove(&safe_path(root,&alias)?)?;
                    if after.contains_key(&alias){changed.insert(alias);}
                }
                // Both paths and the alias count were verified by decode.
                fs::remove_file(chain.intermediate)?;
                fs::remove_file(chain.payload)?;
            }
        }
    }
    let temporary=root.parent().ok_or_else(||fail("missing working tree parent"))?;
    let mut deleting=removed;
    for name in &changed{
        if !name.is_empty() && before.get(name).is_some_and(|old|old.kind!=after[name].kind){deleting.push(name.clone());}
    }
    deleting.sort_by(|a,b|b.len().cmp(&a.len()).then(b.cmp(a)));deleting.dedup();
    'deleting: for name in deleting{
        // A previous interrupted apply may already have removed an ancestor
        // or replaced a directory with its desired non-directory entry.
        for (at,_) in name.match_indices('/'){
            let prefix=&name[..at];
            match fs::symlink_metadata(root.join(prefix)){
                Err(error) if error.kind()==io::ErrorKind::NotFound=>continue 'deleting,
                Err(error)=>return Err(error.into()),
                Ok(meta) if !meta.is_dir() || reparse(&meta)=>{
                    if after.get(prefix).is_some_and(|entry|entry.kind!=InodeKind::Directory) ||
                        !after.contains_key(prefix){continue 'deleting;}
                    return Err(fail("unsafe materialization deletion ancestor"));
                },
                Ok(_)=>{}
            }
        }
        let path=safe_path(root,&name)?;
        if let (Some(desired),Ok(meta))=(after.get(&name),fs::symlink_metadata(&path)){
            if (desired.kind==InodeKind::Directory && meta.is_dir()&&!reparse(&meta)) ||
                kind(&path,&meta,mapped).ok()==Some(desired.kind){continue;}
        }
        remove(&path)?;
    }
    // Make parents first, then recreate changed hardlink groups from a single
    // representative. Unchanged regular files keep their original inode.
    let mut primary=BTreeMap::<u64,PathBuf>::new();
    #[cfg(target_os="android")]
    let mut proot_groups=BTreeMap::<u64,Vec<String>>::new();
    #[cfg(target_os="android")]
    if format.proot(){
        for (name,entry) in after.iter().filter(|(_,entry)|entry.kind!=InodeKind::Directory){
            proot_groups.entry(entry.serial).or_default().push(name.clone());
        }
        for names in proot_groups.values().filter(|names|names.len()>1){
            if after[&names[0]].kind!=InodeKind::RegularFile{return Err(fail("PRoot cannot restore symlink hardlinks"));}
            if names.iter().any(|name|changed.contains(name)){
                changed.extend(names.iter().cloned());
            }
        }
    }
    let mut files=0;let mut bytes=0;
    for (name,entry) in after{
        let target=safe_path(root,name)?;
        if entry.kind==InodeKind::Directory{
            if !target.exists(){fs::create_dir(&target)?;}
            continue;
        }
        #[cfg(target_os="android")]
        if format.proot(){
            if let Some(names)=proot_groups.get(&entry.serial).filter(|names|names.len()>1){
                if !changed.contains(name){continue;}
                if let Some(intermediate)=primary.get(&entry.serial){
                    if fs::symlink_metadata(&target).is_ok(){remove(&target)?;}
                    symlink(intermediate,&target)?;
                    continue;
                }
                let (intermediate,payload)=crate::proot_links::names(root,names.len())?;
                journal.as_mut().ok_or_else(||fail("missing PRoot apply journal"))?.record(&intermediate,&payload,names.clone())?;
                bytes+=write_file(reader,&payload,temporary,entry)?;files+=1;
                symlink(&payload,&intermediate)?;
                if fs::symlink_metadata(&target).is_ok(){remove(&target)?;}
                symlink(&intermediate,&target)?;
                primary.insert(entry.serial,intermediate);
                continue;
            }
        }
        if let Some(first)=primary.get(&entry.serial){
            if changed.contains(name){
                if let Ok(meta)=fs::symlink_metadata(&target){
                    let first_meta=fs::symlink_metadata(first)?;
                    let current=Stamp::of(&target,&meta)?;let first=Stamp::of(first,&first_meta)?;
                    if current.dev==first.dev && current.ino==first.ino{continue;}
                    remove(&target)?;
                }
                fs::hard_link(first,&target)?;
            }
            continue;
        }
        primary.insert(entry.serial,target.clone());
        if !changed.contains(name){continue;}
        let previous=before.get(name);
        match entry.kind{
            InodeKind::RegularFile=>{
                let same=previous.is_some_and(|old|old.kind==entry.kind && old.serial==entry.serial && old.content==entry.content);
                if !same || !target.exists(){bytes+=write_file(reader,&target,temporary,entry)?;files+=1;}
            },
            InodeKind::Symlink=>{
                let target_bytes=SymlinkTarget::decode(&reader.read_canonical(entry.content.ok_or_else(||fail("missing link root"))?)?)?;
                if previous.is_none_or(|old|old.content!=entry.content) || fs::symlink_metadata(&target).is_err(){
                    let mut random=[0;16];getrandom::fill(&mut random).map_err(|_|fail("system randomness unavailable"))?;
                    let temp=temporary.join(format!(".minirp-link-{}",hex::encode(random)));
                    if mapped{
                        use std::io::Write;
                        let mut file=create_file(&temp)?;
                        file.write_all(target_bytes.as_bytes())?;file.sync_all()?;
                    }else{
                        #[cfg(unix)] symlink(std::ffi::OsString::from_vec(target_bytes.as_bytes().to_vec()),&temp)?;
                        #[cfg(windows)] return Err(fail("unmapped Windows symlink"));
                    }
                    if let Err(error)=replace_file(&temp,&target){let _=fs::remove_file(&temp);return Err(error);}
                }
            },
            InodeKind::Directory=>unreachable!(),
        }
    }
    // Child creation alters directory timestamps. Apply bottom-up and restore
    // parent metadata whenever a descendant entry was changed.
    let affected:Vec<_>=changed.iter().chain(before.keys().filter(|name|!after.contains_key(*name))).collect();
    let mut metadata_names:Vec<_>=after.keys().filter(|name|changed.contains(*name)
        || (after[*name].kind==InodeKind::Directory && affected.iter().any(|child|
            name.is_empty() || child.strip_prefix(name.as_str()).is_some_and(|suffix|suffix.starts_with('/'))))).collect();
    metadata_names.sort_by(|a,b|b.len().cmp(&a.len()).then(b.cmp(a)));
    #[cfg(target_os="android")]
    let logical:BTreeMap<_,_>=if format.proot(){
        crate::proot_links::decode(root,walk(root)?)?.entries.into_iter().map(|(name,path,_)|(name,path)).collect()
    }else{BTreeMap::new()};
    let mut applied=BTreeSet::new();
    for name in metadata_names {
        #[cfg(target_os="android")]
        let path=logical.get(name).cloned().unwrap_or(safe_path(root,name)?);
        #[cfg(not(target_os="android"))]
        let path=safe_path(root,name)?;
        if applied.insert(path.clone()){apply_metadata(&path,&after[name],mapped)?;}
    }
    let stamps=stamps(root,format)?;
    #[cfg(unix)] File::open(root)?.sync_all()?;
    #[cfg(target_os="android")]
    if let Some(journal)=journal {journal.finish()?;}
    Ok((Index{revision:String::new(),root:Index::root_id(root)?,stamps},files,bytes))
}
