//! Local Windows Store policy using actual volume and file ACL information.
#![cfg(windows)]
use crate::{fail,Result};
use std::{fs,io,mem,os::windows::{ffi::OsStrExt,fs::MetadataExt},path::Path,ptr};
use std::{fs::{File,OpenOptions},io::{Read,Write},os::windows::{fs::OpenOptionsExt,io::AsRawHandle},path::PathBuf};
use windows_sys::Win32::{
    Foundation::{CloseHandle,LocalFree,HANDLE},
    Security::{
        Authorization::{GetNamedSecurityInfoW,SetNamedSecurityInfoW,SE_FILE_OBJECT},
        CreateWellKnownSid,EqualSid,GetAce,GetAclInformation,GetTokenInformation,
        AddAccessAllowedAceEx,InitializeAcl,ACL_REVISION,OBJECT_INHERIT_ACE,CONTAINER_INHERIT_ACE,PROTECTED_DACL_SECURITY_INFORMATION,
        ACE_HEADER,ACCESS_ALLOWED_ACE,ACL,ACL_SIZE_INFORMATION,AclSizeInformation,
        DACL_SECURITY_INFORMATION,OWNER_SECURITY_INFORMATION,PSECURITY_DESCRIPTOR,PSID,
        SECURITY_MAX_SID_SIZE,TOKEN_QUERY,TOKEN_USER,TokenUser,WinBuiltinAdministratorsSid,WinLocalSystemSid,
    },
    Storage::FileSystem::{
        GetDriveTypeW,GetVolumeInformationW,GetVolumePathNameW,FILE_ATTRIBUTE_REPARSE_POINT,
        GetFileInformationByHandle,GetFileInformationByHandleEx,BY_HANDLE_FILE_INFORMATION,
        FILE_BASIC_INFO,FileBasicInfo,FILE_FLAG_BACKUP_SEMANTICS,FILE_FLAG_OPEN_REPARSE_POINT,
        FILE_SHARE_READ,FILE_SHARE_WRITE,FILE_SHARE_DELETE,FindFirstStreamW,FindNextStreamW,FindClose,
        WIN32_FIND_STREAM_DATA,FindStreamInfoStandard,MoveFileExW,MOVEFILE_REPLACE_EXISTING,MOVEFILE_WRITE_THROUGH,
        FILE_ATTRIBUTE_SPARSE_FILE,
        FILE_ALL_ACCESS,
    },
    System::{
        Threading::{GetCurrentProcess,OpenProcessToken},
        WindowsProgramming::DRIVE_FIXED,
        SystemServices::{ACCESS_ALLOWED_ACE_TYPE,ACCESS_DENIED_ACE_TYPE},
        IO::DeviceIoControl,
        Ioctl::{FSCTL_SET_SPARSE,FSCTL_QUERY_ALLOCATED_RANGES,FILE_ALLOCATED_RANGE_BUFFER},
    },
};

fn wide(path:&Path)->Vec<u16>{
    use std::path::{Component,Prefix};
    let disk = matches!(path.components().next(),
        Some(Component::Prefix(prefix)) if matches!(prefix.kind(),Prefix::Disk(_)));
    let mut result:Vec<u16> = if disk { vec![92,92,63,92] } else {Vec::new()};
    // The caller supplies a verified absolute local path (possibly a future
    // rename target). Preserve already-verbatim paths and use the extended
    // namespace for ordinary drive paths without changing their identity.
    result.extend(path.as_os_str().encode_wide().map(|unit|if disk && unit==47 {92} else {unit}));
    result.push(0);
    result
}
struct Token(HANDLE);
impl Drop for Token{fn drop(&mut self){unsafe{CloseHandle(self.0);}}}
struct Descriptor(PSECURITY_DESCRIPTOR);
impl Drop for Descriptor{fn drop(&mut self){unsafe{LocalFree(self.0 as _);}}}
fn current_user()->Result<Vec<usize>>{
    let mut handle=ptr::null_mut();
    if unsafe{OpenProcessToken(GetCurrentProcess(),TOKEN_QUERY,&mut handle)}==0{return Err(io::Error::last_os_error().into());}
    let token=Token(handle);
    let mut length=0;
    unsafe{GetTokenInformation(token.0,TokenUser,ptr::null_mut(),0,&mut length);}
    if length==0{return Err(io::Error::last_os_error().into());}
    let mut data=vec![0usize;(length as usize).div_ceil(mem::size_of::<usize>())];
    if unsafe{GetTokenInformation(token.0,TokenUser,data.as_mut_ptr().cast(),length,&mut length)}==0{return Err(io::Error::last_os_error().into());}
    Ok(data)
}
fn known_sid(kind:i32)->Result<Vec<usize>>{
    let mut length=SECURITY_MAX_SID_SIZE;
    let mut data=vec![0usize;(length as usize).div_ceil(mem::size_of::<usize>())];
    if unsafe{CreateWellKnownSid(kind,ptr::null_mut(),data.as_mut_ptr().cast(),&mut length)}==0{return Err(io::Error::last_os_error().into());}
    Ok(data)
}
fn private_acl(path:&Path,initialize:bool)->Result<()>{
    let user_data=current_user()?;
    let user=unsafe{(*(user_data.as_ptr().cast::<TOKEN_USER>())).User.Sid};
    let admins=known_sid(WinBuiltinAdministratorsSid)?;
    let system=known_sid(WinLocalSystemSid)?;
    let mut owner:PSID=ptr::null_mut();
    let mut acl:*mut ACL=ptr::null_mut();
    let mut desc:PSECURITY_DESCRIPTOR=ptr::null_mut();
    let status=unsafe{GetNamedSecurityInfoW(wide(path).as_ptr(),SE_FILE_OBJECT,OWNER_SECURITY_INFORMATION|DACL_SECURITY_INFORMATION,
        &mut owner,ptr::null_mut(),&mut acl,ptr::null_mut(),&mut desc)};
    if status!=0{return Err(io::Error::from_raw_os_error(status as i32).into());}
    let _descriptor=Descriptor(desc);
    if owner.is_null() || acl.is_null() || unsafe{EqualSid(owner,user)}==0{
        return Err(fail("Store directory owner/ACL is not private"));
    }
    if initialize && fs::read_dir(path)?.next().is_none(){
        // Protect only an empty, owner-verified, fixed-volume Store directory.
        // Its future SQLite files inherit this DACL. Existing working data or
        // stores with broad ACLs are refused instead of silently repermissioned.
        let mut bytes=[0usize;128];let acl=bytes.as_mut_ptr().cast::<ACL>();
        if unsafe{InitializeAcl(acl,mem::size_of_val(&bytes) as u32,ACL_REVISION)}==0{
            return Err(io::Error::last_os_error().into());
        }
        for sid in [user,admins.as_ptr() as PSID,system.as_ptr() as PSID]{
            if unsafe{AddAccessAllowedAceEx(acl,ACL_REVISION,OBJECT_INHERIT_ACE|CONTAINER_INHERIT_ACE,FILE_ALL_ACCESS,sid)}==0{
                return Err(io::Error::last_os_error().into());
            }
        }
        let status=unsafe{SetNamedSecurityInfoW(wide(path).as_ptr(),SE_FILE_OBJECT,DACL_SECURITY_INFORMATION|PROTECTED_DACL_SECURITY_INFORMATION,
            ptr::null_mut(),ptr::null_mut(),acl,ptr::null())};
        if status!=0{return Err(io::Error::from_raw_os_error(status as i32).into());}
        return private_acl(path,false);
    }
    let allowed=|sid:PSID| unsafe{
        EqualSid(sid,user)!=0 || EqualSid(sid,admins.as_ptr() as PSID)!=0 || EqualSid(sid,system.as_ptr() as PSID)!=0
    };
    let mut info:ACL_SIZE_INFORMATION=unsafe{mem::zeroed()};
    if unsafe{GetAclInformation(acl,(&mut info as *mut ACL_SIZE_INFORMATION).cast(),mem::size_of::<ACL_SIZE_INFORMATION>() as u32,AclSizeInformation)}==0{
        return Err(io::Error::last_os_error().into());
    }
    for index in 0..info.AceCount{
        let mut ace=ptr::null_mut();
        if unsafe{GetAce(acl,index,&mut ace)}==0 || ace.is_null(){return Err(fail("invalid Store ACL"));}
        let header=unsafe{&*(ace.cast::<ACE_HEADER>())};
        match u32::from(header.AceType){
            ACCESS_ALLOWED_ACE_TYPE=>{
                let ace=unsafe{&*(ace.cast::<ACCESS_ALLOWED_ACE>())};
                if !allowed((&ace.SidStart as *const u32) as PSID){return Err(fail("Store directory grants another security principal"));}
            },
            ACCESS_DENIED_ACE_TYPE=>{},
            _=>return Err(fail("Store ACL contains an unsupported ACE")),
        }
    }
    Ok(())
}

pub fn private_store(path:&Path,initialize:bool)->Result<()>{
    for ancestor in path.ancestors().filter(|p|!p.as_os_str().is_empty()){
        let meta=fs::symlink_metadata(ancestor)?;
        if meta.file_attributes()&FILE_ATTRIBUTE_REPARSE_POINT!=0{return Err(fail("Store path has a reparse point"));}
    }
    let mut root=[0u16;32768];
    if unsafe{GetVolumePathNameW(wide(path).as_ptr(),root.as_mut_ptr(),root.len() as u32)}==0{return Err(io::Error::last_os_error().into());}
    if unsafe{GetDriveTypeW(root.as_ptr())}!=DRIVE_FIXED{return Err(fail("Store volume is not a fixed local disk"));}
    let mut filesystem=[0u16;32];
    if unsafe{GetVolumeInformationW(root.as_ptr(),ptr::null_mut(),0,ptr::null_mut(),ptr::null_mut(),ptr::null_mut(),
        filesystem.as_mut_ptr(),filesystem.len() as u32)}==0{return Err(io::Error::last_os_error().into());}
    let len=filesystem.iter().position(|c|*c==0).ok_or_else(||fail("invalid filesystem name"))?;
    if !matches!(String::from_utf16(&filesystem[..len])?.as_str(),"NTFS"|"ReFS"){
        return Err(fail("Store volume must be NTFS or ReFS"));
    }
    private_acl(path,initialize)
}
pub fn private_file(path:&Path,meta:&fs::Metadata)->Result<()>{
    if meta.file_attributes()&FILE_ATTRIBUTE_REPARSE_POINT!=0 || stamp(path,meta)?.links!=1 {
        return Err(fail("Store member linkage mismatch"));
    }
    private_acl(path,false)
}

pub fn open_file(path:&Path,write:bool)->Result<File>{
    let file=OpenOptions::new().read(true).write(write)
        .share_mode(FILE_SHARE_READ|FILE_SHARE_WRITE|FILE_SHARE_DELETE)
        .custom_flags(FILE_FLAG_BACKUP_SEMANTICS|FILE_FLAG_OPEN_REPARSE_POINT).open(path)?;
    if file.metadata()?.file_attributes()&FILE_ATTRIBUTE_REPARSE_POINT!=0{
        return Err(fail("working tree contains a reparse point"));
    }
    Ok(file)
}
pub fn posix_time(value:u64)->(i64,i64){
    let seconds=(value/10_000_000) as i64-11_644_473_600i64;
    let nanos=((value%10_000_000)*100) as i64;
    (seconds,nanos)
}
pub fn stamp(path:&Path,metadata:&fs::Metadata)->Result<crate::native::Stamp>{
    let file=open_file(path,false)?;
    let handle=file.as_raw_handle() as HANDLE;
    let mut info:BY_HANDLE_FILE_INFORMATION=unsafe{mem::zeroed()};
    let mut basic:FILE_BASIC_INFO=unsafe{mem::zeroed()};
    if unsafe{GetFileInformationByHandle(handle,&mut info)}==0 ||
        unsafe{GetFileInformationByHandleEx(handle,FileBasicInfo,(&mut basic as *mut FILE_BASIC_INFO).cast(),mem::size_of::<FILE_BASIC_INFO>() as u32)}==0{
        return Err(io::Error::last_os_error().into());
    }
    let (mtime,mtime_ns)=posix_time(basic.LastWriteTime as u64);
    let (ctime,ctime_ns)=posix_time(basic.ChangeTime as u64);
    Ok(crate::native::Stamp{
        dev:u64::from(info.dwVolumeSerialNumber),ino:(u64::from(info.nFileIndexHigh)<<32)|u64::from(info.nFileIndexLow),
        size:(u64::from(info.nFileSizeHigh)<<32)|u64::from(info.nFileSizeLow),links:u64::from(info.nNumberOfLinks),
        mode:if metadata.is_dir(){0o040700}else{0o100600},mtime,mtime_ns,ctime,ctime_ns,uid:1000,gid:1000,
    })
}
fn attribute_path(path:&Path,name:&str)->Result<PathBuf>{
    if !name.starts_with("user.") || name.contains([':','/','\\','\0']) || name.len()>255{
        return Err(fail("invalid mapped extended attribute"));
    }
    let mut path=path.as_os_str().to_owned();path.push(":");path.push(name);
    Ok(PathBuf::from(path))
}
struct FindStream(HANDLE);
impl Drop for FindStream{fn drop(&mut self){unsafe{FindClose(self.0);}}}
pub fn list_attrs(path:&Path)->Result<Vec<String>>{
    let mut data:WIN32_FIND_STREAM_DATA=unsafe{mem::zeroed()};
    let handle=unsafe{FindFirstStreamW(wide(path).as_ptr(),FindStreamInfoStandard,(&mut data as *mut WIN32_FIND_STREAM_DATA).cast(),0)};
    if handle==windows_sys::Win32::Foundation::INVALID_HANDLE_VALUE{
        let error=io::Error::last_os_error();
        // ERROR_HANDLE_EOF means the directory has no streams.
        if error.raw_os_error()==Some(38){return Ok(Vec::new());}
        return Err(error.into());
    }
    let guarded=FindStream(handle);let mut result=Vec::new();
    loop{
        let len=data.cStreamName.iter().position(|c|*c==0).ok_or_else(||fail("invalid NTFS stream name"))?;
        let name=String::from_utf16(&data.cStreamName[..len])?;
        let name=name.strip_prefix(':').and_then(|s|s.strip_suffix(":$DATA")).ok_or_else(||fail("unsupported NTFS stream type"))?;
        if !name.is_empty(){attribute_path(path,name)?;result.push(name.to_owned());}
        if unsafe{FindNextStreamW(guarded.0,(&mut data as *mut WIN32_FIND_STREAM_DATA).cast())}==0{
            let error=io::Error::last_os_error();
            if error.raw_os_error()==Some(38){break;}
            return Err(error.into());
        }
    }
    Ok(result)
}
pub fn get_attr(path:&Path,name:&str)->Result<Option<Vec<u8>>>{
    let path=attribute_path(path,name)?;
    let file=match OpenOptions::new().read(true).custom_flags(FILE_FLAG_OPEN_REPARSE_POINT).open(path){
        Ok(file)=>file,
        Err(e) if e.kind()==io::ErrorKind::NotFound=>return Ok(None),
        Err(e)=>return Err(e.into()),
    };
    let mut data=Vec::new();file.take(65537).read_to_end(&mut data)?;
    if data.len()>65536{return Err(fail("mapped extended attribute limit"));}
    Ok(Some(data))
}
pub fn set_attr(path:&Path,name:&str,value:&[u8])->Result<()>{
    let path=attribute_path(path,name)?;
    let mut file=OpenOptions::new().write(true).create(true).truncate(true).custom_flags(FILE_FLAG_OPEN_REPARSE_POINT).open(path)?;
    file.write_all(value)?;file.sync_all()?;
    Ok(())
}
pub fn remove_attr(path:&Path,name:&str)->Result<()>{Ok(fs::remove_file(attribute_path(path,name)?)?)}
pub fn replace_file(from:&Path,to:&Path)->Result<()>{
    if unsafe{MoveFileExW(wide(from).as_ptr(),wide(to).as_ptr(),MOVEFILE_REPLACE_EXISTING|MOVEFILE_WRITE_THROUGH)}==0{
        return Err(io::Error::last_os_error().into());
    }
    Ok(())
}
pub fn mark_sparse(file:&File)->Result<()>{
    let mut bytes=0;
    if unsafe{DeviceIoControl(file.as_raw_handle() as HANDLE,FSCTL_SET_SPARSE,ptr::null(),0,ptr::null_mut(),0,&mut bytes,ptr::null_mut())}==0{
        return Err(io::Error::last_os_error().into());
    }
    Ok(())
}
pub fn sparse(file:&File,meta:&fs::Metadata)->Result<Option<Vec<(u64,u64)>>>{
    if meta.file_attributes()&FILE_ATTRIBUTE_SPARSE_FILE==0{return Ok(None);}
    let logical=meta.len();let mut position=0;let mut extents=Vec::new();
    while position<logical{
        let range=FILE_ALLOCATED_RANGE_BUFFER{FileOffset:position.try_into()?,Length:(logical-position).try_into()?};
        let mut output:[FILE_ALLOCATED_RANGE_BUFFER;128]=unsafe{mem::zeroed()};
        let mut bytes=0;
        let success=unsafe{DeviceIoControl(file.as_raw_handle() as HANDLE,FSCTL_QUERY_ALLOCATED_RANGES,
            (&range as *const FILE_ALLOCATED_RANGE_BUFFER).cast(),mem::size_of_val(&range) as u32,
            output.as_mut_ptr().cast(),mem::size_of_val(&output) as u32,&mut bytes,ptr::null_mut())};
        let more=success==0 && io::Error::last_os_error().raw_os_error()==Some(234);
        if success==0 && !more{return Err(io::Error::last_os_error().into());}
        let count=bytes as usize/mem::size_of::<FILE_ALLOCATED_RANGE_BUFFER>();
        if count>output.len(){return Err(fail("invalid sparse extent output"));}
        for item in &output[..count]{
            let start=u64::try_from(item.FileOffset)?;
            let end=start.checked_add(item.Length.try_into()?).ok_or_else(||fail("sparse extent overflow"))?.min(logical);
            if start<position || end<=start{return Err(fail("invalid sparse extent"));}
            extents.push((start,end-start));position=end;
        }
        if !more{break;}else if count==0{return Err(fail("sparse query made no progress"));}
    }
    if extents.last().is_none_or(|(start,len)|start+len<logical){extents.push((logical,0));}
    Ok(Some(extents))
}
