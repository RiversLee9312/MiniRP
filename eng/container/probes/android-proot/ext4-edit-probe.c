/* Experimental libext2fs update for the synthetic branch image only.
 * The test creates branch.raw as a byte-for-byte separate input first. */
#include <ext2fs/ext2fs.h>
#include <stdio.h>
#include <string.h>
#include <sys/stat.h>

static int failed(errcode_t error, const char *operation) {
    if (error) fprintf(stderr, "%s: libext2fs error %ld\n", operation, (long)error);
    return error != 0;
}

int main(int argc, char **argv) {
    struct stat image;
    if (argc != 2 || lstat(argv[1], &image) || !S_ISREG(image.st_mode)) return 2;
    const char *basename = strrchr(argv[1], '/');
    if (strcmp(basename ? basename + 1 : argv[1], "branch.raw")) return 2;
    ext2_filsys fs;
    errcode_t error=ext2fs_open(argv[1],EXT2_FLAG_RW|EXT2_FLAG_64BITS,0,0,unix_io_manager,&fs);
    if (failed(error,"open copy")) return 3;
    ext2_ino_t inode;
    struct ext2_inode metadata;
    if (failed(ext2fs_read_bitmaps(fs),"read bitmaps") ||
        failed(ext2fs_namei(fs,EXT2_ROOT_INO,EXT2_ROOT_INO,"/regular.txt",&inode),"resolve fixture") ||
        failed(ext2fs_read_inode(fs,inode,&metadata),"read fixture inode") ||
        !LINUX_S_ISREG(metadata.i_mode) || metadata.i_links_count != 2) {
        ext2fs_close(fs);
        return 4;
    }
    ext2_file_t file;
    if (failed(ext2fs_file_open(fs,inode,EXT2_FILE_WRITE,&file),"open fixture inode")) {
        ext2fs_close(fs);
        return 5;
    }
    const char text[]="branch-modified";
    unsigned int written=0;
    int result=0;
    error=ext2fs_file_write(file,text,sizeof(text)-1,&written);
    if (failed(error,"write fixture inode") || written!=sizeof(text)-1 ||
        failed(ext2fs_file_set_size2(file,sizeof(text)-1),"set fixture size")) result=6;
    if (failed(ext2fs_file_close(file),"close file")) result=7;
    if (failed(ext2fs_close(fs),"close branch image")) result=8;
    return result;
}
