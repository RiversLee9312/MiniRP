/* Legacy disk conversion. Only the upstream ext2fs checker sees the writeable
 * in-memory journal view. The source image is opened read-only, never mounted. */
#define _FILE_OFFSET_BITS 64
#include <sys/types.h>
#include <ext2fs/ext2fs.h>
#include <errno.h>
#include <fcntl.h>
#include <unistd.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifdef _WIN32
#define seek_file _fseeki64
#define tell_file _ftelli64
#else
#define seek_file fseeko
#define tell_file ftello
#endif

enum { PAGE_SIZE = 4096, BUCKETS = 65536, MAX_PAGES = 65536, MAX_DEPTH = 256 };
struct page { uint64_t index; struct page *next; unsigned char data[PAGE_SIZE]; };
static struct page *pages[BUCKETS];
static size_t page_count;
static FILE *source;
static uint64_t source_size;
static const char *source_name;
static FILE *archive;
static const char *created_archive;
static ext2_filsys filesystem;

static void discard_partial(void) {
    if (created_archive) {
        if (archive) fclose(archive);
        remove(created_archive);
    }
}

static void fail(const char *message) {
    fprintf(stderr, "%s\n", message);
    exit(4);
}

static void checked(errcode_t result, const char *message) {
    if (result) {
        fprintf(stderr, "%s (%ld)\n", message, (long)result);
        exit(4);
    }
}

static void *memory(size_t size) {
    void *result = malloc(size);
    if (!result) fail("Legacy migration memory exhausted.");
    return result;
}

static errcode_t backing_read(uint64_t offset, void *data, size_t size) {
    if (offset > source_size || size > source_size - offset ||
        seek_file(source, offset, SEEK_SET) || fread(data, 1, size, source) != size)
        return EXT2_ET_SHORT_READ;
    return 0;
}

static struct page *find_page(uint64_t index) {
    for (struct page *entry = pages[index % BUCKETS]; entry; entry = entry->next)
        if (entry->index == index) return entry;
    return NULL;
}

static errcode_t transfer(uint64_t offset, size_t size, void *buffer, int write) {
    if (offset > source_size || size > source_size - offset) return EXT2_ET_SHORT_READ;
    unsigned char *bytes = buffer;
    while (size) {
        uint64_t index = offset / PAGE_SIZE;
        size_t within = offset % PAGE_SIZE;
        size_t amount = PAGE_SIZE - within;
        if (amount > size) amount = size;
        struct page *entry = find_page(index);
        if (!entry && write) {
            if (page_count >= MAX_PAGES) return EXT2_ET_NO_MEMORY;
            entry = malloc(sizeof(*entry));
            if (!entry) return EXT2_ET_NO_MEMORY;
            entry->index = index;
            size_t available = source_size - index * PAGE_SIZE < PAGE_SIZE ?
                (size_t)(source_size - index * PAGE_SIZE) : PAGE_SIZE;
            errcode_t status = backing_read(index * PAGE_SIZE, entry->data, available);
            if (status) { free(entry); return status; }
            entry->next = pages[index % BUCKETS];
            pages[index % BUCKETS] = entry;
            ++page_count;
        }
        if (write) memcpy(entry->data + within, bytes, amount);
        else if (entry) memcpy(bytes, entry->data + within, amount);
        else {
            errcode_t status = backing_read(offset, bytes, amount);
            if (status) return status;
        }
        bytes += amount;
        offset += amount;
        size -= amount;
    }
    return 0;
}

static struct struct_io_manager manager;

static errcode_t open_view(const char *name, int flags, io_channel *result) {
    (void)flags;
    if (!source || strcmp(name, source_name)) return EXT2_ET_FILE_RO;
    io_channel channel = calloc(1, sizeof(*channel));
    if (!channel) return EXT2_ET_NO_MEMORY;
    channel->name = strdup(name);
    if (!channel->name) { free(channel); return EXT2_ET_NO_MEMORY; }
    channel->magic = EXT2_ET_MAGIC_IO_CHANNEL;
    channel->manager = &manager;
    channel->block_size = 1024;
    channel->refcount = 1;
    *result = channel;
    return 0;
}

static errcode_t close_view(io_channel channel) {
    if (--channel->refcount == 0) { free(channel->name); free(channel); }
    return 0;
}

static errcode_t block_size(io_channel channel, int size) {
    if (size < 512 || size > 65536 || (size & (size - 1))) return EINVAL;
    channel->block_size = size;
    return 0;
}

static errcode_t blocks(io_channel channel, unsigned long long block, int count, void *data, int write) {
    if (block > UINT64_MAX / channel->block_size) return EINVAL;
    uint64_t size = count < 0 ? -(int64_t)count : (uint64_t)count * channel->block_size;
    if (size > SIZE_MAX) return EINVAL;
    return transfer(block * channel->block_size, (size_t)size, data, write);
}

static errcode_t read64(io_channel c, unsigned long long b, int n, void *d) { return blocks(c,b,n,d,0); }
static errcode_t write64(io_channel c, unsigned long long b, int n, const void *d) { return blocks(c,b,n,(void *)d,1); }
static errcode_t read32(io_channel c, unsigned long b, int n, void *d) { return read64(c,b,n,d); }
static errcode_t write32(io_channel c, unsigned long b, int n, const void *d) { return write64(c,b,n,d); }
static errcode_t flush_view(io_channel channel) { (void)channel; return 0; }
static errcode_t write_bytes(io_channel c, unsigned long offset, int n, const void *data) {
    (void)c;
    if (n < 0) return EINVAL;
    return transfer(offset, (size_t)n, (void *)data, 1);
}
static struct struct_io_manager manager = {
    .magic = EXT2_ET_MAGIC_IO_MANAGER, .name = "MiniRP read-only journal view",
    .open = open_view, .close = close_view, .set_blksize = block_size,
    .read_blk = read32, .write_blk = write32, .flush = flush_view,
    .write_byte = write_bytes, .read_blk64 = read64, .write_blk64 = write64
};
io_manager minirp_migration_io = &manager;

static void write_archive(const void *bytes, size_t size) {
    if (fwrite(bytes, 1, size, archive) != size) fail("Cannot write migration archive.");
}
static void pad(uint64_t size) {
    static const char zero[512];
    write_archive(zero, (512 - size % 512) % 512);
}

struct pax { char *bytes; size_t length; };
static void attribute(struct pax *pax, const char *key, const void *value, size_t amount) {
    size_t content = strlen(key) + amount + 3;
    size_t length = content + 1, digits;
    char number[32];
    do {
        digits = (size_t)snprintf(number, sizeof(number), "%zu", length);
        if (length == content + digits) break;
        length = content + digits;
    } while (1);
    if (length > 16 * 1024 * 1024 || pax->length > 16 * 1024 * 1024 - length)
        fail("Oversized legacy metadata.");
    char *resized = realloc(pax->bytes, pax->length + length);
    if (!resized) fail("Legacy migration memory exhausted.");
    pax->bytes = resized;
    char *at = resized + pax->length;
    memcpy(at, number, digits); at += digits; *at++ = ' ';
    memcpy(at, key, strlen(key)); at += strlen(key); *at++ = '=';
    memcpy(at, value, amount); at += amount; *at = '\n';
    pax->length += length;
}
static void number_attribute(struct pax *pax, const char *key, uint64_t value) {
    char text[32];
    size_t length = (size_t)snprintf(text, sizeof(text), "%llu", (unsigned long long)value);
    attribute(pax, key, text, length);
}

static void octal(char *field, size_t size, uint64_t value) {
    char buffer[32];
    int len = snprintf(buffer, sizeof(buffer), "%llo", (unsigned long long)value);
    if (len < 0 || (size_t)len >= size) fail("Legacy tar value is too large.");
    memset(field, '0', size - 1);
    memcpy(field + size - 1 - len, buffer, (size_t)len);
    field[size - 1] = '\0';
}

static void tar_header(char type, unsigned mode, unsigned uid, unsigned gid, uint64_t length) {
    unsigned char header[512] = {0};
    memcpy(header, "workspace-entry", 15);
    octal((char *)header + 100, 8, mode & 07777);
    octal((char *)header + 108, 8, uid);
    octal((char *)header + 116, 8, gid);
    octal((char *)header + 124, 12, length);
    octal((char *)header + 136, 12, 0);
    memset(header + 148, ' ', 8);
    header[156] = type;
    memcpy(header + 257, "ustar", 5);
    memcpy(header + 263, "00", 2);
    unsigned checksum = 0;
    for (size_t i = 0; i < sizeof(header); ++i) checksum += header[i];
    octal((char *)header + 148, 7, checksum);
    header[155] = ' ';
    write_archive(header, sizeof(header));
}

static void begin_entry(struct pax *pax, char type, const struct ext2_inode_large *inode, uint64_t length) {
    tar_header('x', 0600, 0, 0, pax->length);
    write_archive(pax->bytes, pax->length);
    pad(pax->length);
    free(pax->bytes);
    tar_header(type, inode->i_mode, inode_uid(*inode), inode_gid(*inode), length);
}

struct range { uint64_t offset, length; struct range *next; };
struct ranges { struct range *first, *last; uint64_t total, size; size_t count; };
static int extent(ext2_filsys fs, blk64_t *block, e2_blkcnt_t index, blk64_t ref, int offset, void *data) {
    (void)ref; (void)offset;
    struct ranges *ranges = data;
    if (index < 0 || !*block) return 0;
    uint64_t start = (uint64_t)index * fs->blocksize;
    if (start >= ranges->size) return 0;
    uint64_t length = fs->blocksize;
    if (length > ranges->size - start) length = ranges->size - start;
    if (ranges->last && ranges->last->offset + ranges->last->length == start)
        ranges->last->length += length;
    else {
        struct range *part = memory(sizeof(*part));
        *part = (struct range){start, length, NULL};
        if (ranges->last) ranges->last->next = part;
        else ranges->first = part;
        ranges->last = part;
        if (++ranges->count > 1000000) fail("Legacy file contains too many sparse extents.");
    }
    ranges->total += length;
    return 0;
}

static int append_xattr(char *name, char *value, size_t length, void *data) {
    char *key = memory(strlen(name) + sizeof("SCHILY.xattr."));
    sprintf(key, "SCHILY.xattr.%s", name);
    attribute(data, key, value, length);
    free(key);
    return 0;
}

static void timestamp_attribute(struct pax *pax, const char *key, uint32_t base, uint32_t extra) {
    unsigned ns = extra >> 2;
    int64_t seconds = (int64_t)(int32_t)base + ((int64_t)(extra & 3) << 32);
    if (ns >= 1000000000) fail("Invalid legacy file timestamp.");
    char time[64];
    if (seconds < 0 && ns) snprintf(time, sizeof(time), "-%llu.%09u", (unsigned long long)(-(seconds + 1)), 1000000000 - ns);
    else snprintf(time, sizeof(time), "%lld.%09u", (long long)seconds, ns);
    attribute(pax, key, time, strlen(time));
}
static void metadata(struct pax *pax, const char *path, ext2_ino_t number, struct ext2_inode_large *inode) {
    checked(ext2fs_read_inode_full(filesystem, number, (struct ext2_inode *)inode, sizeof(*inode)), "Read legacy inode");
    attribute(pax, "path", path, strlen(path));
    number_attribute(pax, "uid", inode_uid(*inode));
    number_attribute(pax, "gid", inode_gid(*inode));
    timestamp_attribute(pax, "mtime", inode->i_mtime, inode->i_mtime_extra);
    timestamp_attribute(pax, "atime", inode->i_atime, inode->i_atime_extra);
    struct ext2_xattr_handle *xattrs = NULL;
    checked(ext2fs_xattrs_open(filesystem, number, &xattrs), "Open legacy attributes");
    checked(ext2fs_xattrs_read(xattrs), "Read legacy attributes");
    checked(ext2fs_xattrs_iterate(xattrs, append_xattr, pax), "Enumerate legacy attributes");
    checked(ext2fs_xattrs_close(&xattrs), "Close legacy attributes");
}

struct link { ext2_ino_t inode; char *path; unsigned expected, seen; struct link *next; };
static struct link *links[BUCKETS];
static struct link *track(ext2_ino_t number, const char *path, unsigned count) {
    for (struct link *item = links[number % BUCKETS]; item; item = item->next) {
        if (item->inode == number) {
            if (item->expected != count || ++item->seen > count) fail("Inconsistent legacy hard links.");
            return item;
        }
    }
    struct link *item = memory(sizeof(*item));
    *item = (struct link){number, strdup(path), count, 1, links[number % BUCKETS]};
    if (!item->path) fail("Legacy migration memory exhausted.");
    links[number % BUCKETS] = item;
    return item;
}

static void export_node(ext2_ino_t number, const char *path, unsigned depth);
struct directory { const char *path; unsigned depth; size_t entries; };
static int child(ext2_ino_t dir, int kind, struct ext2_dir_entry *entry, int offset, int blocksize, char *buffer, void *data) {
    (void)dir; (void)kind; (void)offset; (void)blocksize; (void)buffer;
    struct directory *parent = data;
    unsigned length = ext2fs_dirent_name_len(entry);
    if (!entry->inode || (length == 1 && entry->name[0] == '.') ||
        (length == 2 && !memcmp(entry->name, "..", 2))) return 0;
    if (!length || length > 255 || memchr(entry->name, '/', length) || memchr(entry->name, 0, length))
        fail("Invalid legacy directory entry.");
    if (++parent->entries > 1000000) fail("Too many entries in legacy directory.");
    char *path = memory(strlen(parent->path) + length + 2);
    sprintf(path, "%s/%.*s", parent->path, (int)length, entry->name);
    export_node(entry->inode, path, parent->depth + 1);
    free(path);
    return 0;
}

static void regular(ext2_ino_t number, struct pax *pax, const struct ext2_inode_large *inode) {
    uint64_t size = EXT2_I_SIZE((const struct ext2_inode *)inode);
    struct ranges ranges = {.size = size};
    checked(ext2fs_block_iterate3(filesystem, number, BLOCK_FLAG_DATA_ONLY | BLOCK_FLAG_READ_ONLY, NULL, extent, &ranges), "Read legacy extents");
    if (ranges.total > size) fail("Invalid legacy file extents.");
    if (ranges.total != size) {
        number_attribute(pax, "GNU.sparse.size", size);
        number_attribute(pax, "GNU.sparse.numblocks", ranges.count + 1);
        struct pax map = {0};
        for (struct range *range = ranges.first; range; range = range->next) {
            char item[64];
            size_t length = (size_t)snprintf(item, sizeof(item), "%llu,%llu,", (unsigned long long)range->offset, (unsigned long long)range->length);
            char *next = realloc(map.bytes, map.length + length);
            if (!next) fail("Legacy migration memory exhausted.");
            map.bytes = next; memcpy(map.bytes + map.length, item, length); map.length += length;
        }
        char end[64];
        size_t length = (size_t)snprintf(end, sizeof(end), "%llu,0", (unsigned long long)size);
        char *next = realloc(map.bytes, map.length + length);
        if (!next) fail("Legacy migration memory exhausted.");
        memcpy(next + map.length, end, length);
        attribute(pax, "GNU.sparse.map", next, map.length + length);
        free(next);
    }
    begin_entry(pax, '0', inode, ranges.total);
    ext2_file_t file;
    checked(ext2fs_file_open(filesystem, number, 0, &file), "Open legacy file");
    unsigned char buffer[65536];
    for (struct range *range = ranges.first; range;) {
        checked(ext2fs_file_llseek(file, range->offset, EXT2_SEEK_SET, NULL), "Seek legacy file");
        uint64_t remaining = range->length;
        while (remaining) {
            unsigned amount = remaining > sizeof(buffer) ? sizeof(buffer) : (unsigned)remaining, actual = 0;
            checked(ext2fs_file_read(file, buffer, amount, &actual), "Read legacy file");
            if (actual != amount) fail("Truncated legacy file.");
            write_archive(buffer, actual);
            remaining -= actual;
        }
        struct range *next = range->next;
        free(range);
        range = next;
    }
    checked(ext2fs_file_close(file), "Close legacy file");
    pad(ranges.total);
}

static int count_child(ext2_ino_t dir, int kind, struct ext2_dir_entry *entry,
    int offset, int blocksize, char *buffer, void *data) {
    (void)dir; (void)kind; (void)offset; (void)blocksize; (void)buffer;
    unsigned length = ext2fs_dirent_name_len(entry);
    if (entry->inode && !(length == 1 && entry->name[0] == '.') &&
        !(length == 2 && !memcmp(entry->name, "..", 2))) ++*(unsigned *)data;
    return 0;
}

static void export_node(ext2_ino_t number, const char *path, unsigned depth) {
    if (depth > MAX_DEPTH) fail("Legacy directory hierarchy exceeds the migration limit.");
    struct ext2_inode_large inode = {0};
    struct pax pax = {0};
    metadata(&pax, path, number, &inode);
    if (!strcmp(path, "./lost+found") && LINUX_S_ISDIR(inode.i_mode) && inode_uid(inode) == 0 && inode_gid(inode) == 0 &&
        (inode.i_mode & 07777) == 0700) {
        unsigned count = 0;
        checked(ext2fs_dir_iterate2(filesystem, number, 0, NULL, count_child, &count), "Verify legacy lost+found");
        if (count) fail("Legacy lost+found contains recovered data.");
        free(pax.bytes);
        return;
    }
    if (inode.i_flags & (EXT2_IMMUTABLE_FL | EXT2_APPEND_FL | EXT4_ENCRYPT_FL | EXT4_VERITY_FL | EXT4_CASEFOLD_FL))
        fail("Legacy inode flags cannot be safely materialized.");
    if (inode_uid(inode) != 1000 || inode_gid(inode) != 1000 || (inode.i_mode & 06000))
        fail("Legacy file ownership or set-id permissions cannot be safely materialized.");
    if (LINUX_S_ISDIR(inode.i_mode)) {
        begin_entry(&pax, '5', &inode, 0);
        struct directory parent = {path, depth, 0};
        checked(ext2fs_dir_iterate2(filesystem, number, 0, NULL, child, &parent), "Read legacy directory");
        return;
    }
    struct link *link = track(number, path, inode.i_links_count);
    if (link->seen > 1) {
        attribute(&pax, "linkpath", link->path, strlen(link->path));
        begin_entry(&pax, '1', &inode, 0);
        return;
    }
    if (LINUX_S_ISREG(inode.i_mode)) regular(number, &pax, &inode);
    else if (LINUX_S_ISLNK(inode.i_mode)) {
        uint64_t size = EXT2_I_SIZE((struct ext2_inode *)&inode);
        if (!size || size > 65536) fail("Invalid legacy symbolic link.");
        char *target = memory((size_t)size);
        if (ext2fs_is_fast_symlink((struct ext2_inode *)&inode)) memcpy(target, inode.i_block, (size_t)size);
        else {
            ext2_file_t file;
            unsigned actual;
            checked(ext2fs_file_open(filesystem, number, 0, &file), "Open legacy symbolic link");
            checked(ext2fs_file_read(file, target, (unsigned)size, &actual), "Read legacy symbolic link");
            checked(ext2fs_file_close(file), "Close legacy symbolic link");
            if (actual != size) fail("Truncated legacy symbolic link.");
        }
        if (memchr(target, 0, (size_t)size)) fail("Invalid legacy symbolic link.");
        attribute(&pax, "linkpath", target, (size_t)size);
        free(target);
        begin_entry(&pax, '2', &inode, 0);
    } else fail("Legacy special filesystem object cannot be safely materialized.");
}

extern int minirp_verified_fsck(int argc, char **argv);

/* The e2fsck entry point has its I/O manager explicitly substituted and its
 * repair prompts restricted. It uses the upstream journal implementation. */
int main(int argc, char **argv) {
    if (argc != 3) return 2;
    source_name = argv[1];
    source = fopen(source_name, "rb");
    if (!source || seek_file(source, 0, SEEK_END)) fail("Cannot open read-only legacy source.");
    int64_t size = tell_file(source);
    if (size <= 0) fail("Invalid legacy source length.");
    source_size = (uint64_t)size;
    checked(ext2fs_open(source_name, EXT2_FLAG_64BITS, 0, 0, minirp_migration_io, &filesystem), "Open legacy volume");
    if (filesystem->super->s_journal_dev || !filesystem->super->s_journal_inum ||
        filesystem->super->s_last_orphan || (filesystem->super->s_state & EXT2_ERROR_FS))
        fail("Legacy filesystem requires unsupported recovery.");
    checked(ext2fs_close_free(&filesystem), "Close initial legacy volume");
    char *arguments[] = {"e2fsck", "-f", "-p", (char *)source_name, NULL};
    int status = minirp_verified_fsck(4, arguments);
    if (status != 0 && status != 1) fail("Legacy filesystem failed strict checking.");
    checked(ext2fs_open(source_name, EXT2_FLAG_64BITS, 0, 0, minirp_migration_io, &filesystem), "Open verified legacy volume");
    if (ext2fs_has_feature_journal_needs_recovery(filesystem->super) ||
        ext2fs_has_feature_orphan_present(filesystem->super) ||
        !(filesystem->super->s_state & EXT2_VALID_FS) || (filesystem->super->s_state & EXT2_ERROR_FS))
        fail("Legacy journal recovery did not produce a clean filesystem.");
    int flags = O_WRONLY | O_CREAT | O_EXCL;
#ifdef O_BINARY
    flags |= O_BINARY;
#endif
    int output = open(argv[2], flags, 0600);
    if (output < 0) fail("Cannot create the migration archive.");
    created_archive = argv[2];
    if (atexit(discard_partial)) fail("Cannot register migration cleanup.");
    archive = fdopen(output, "wb");
    if (!archive) fail("Cannot create the migration archive.");
    export_node(EXT2_ROOT_INO, ".", 0);
    for (unsigned bucket = 0; bucket < BUCKETS; ++bucket)
        for (struct link *link = links[bucket]; link; link = link->next)
            if (link->seen != link->expected) fail("Incomplete legacy hard links.");
    static const char end[1024];
    write_archive(end, sizeof(end));
    if (fflush(archive)) fail("Cannot finish migration archive.");
    int close_status = fclose(archive);
    archive = NULL;
    if (close_status) fail("Cannot finish migration archive.");
    checked(ext2fs_close_free(&filesystem), "Close verified legacy volume");
    fclose(source);
    created_archive = NULL;
    return 0;
}
