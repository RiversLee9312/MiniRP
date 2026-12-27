#import <Foundation/Foundation.h>
#import <CoreGraphics/CoreGraphics.h>
#import <ImageIO/ImageIO.h>
#include <errno.h>
#include <limits.h>
#include <math.h>
#include <stdlib.h>
#include <string.h>

static void fail(const char *message) {
    fprintf(stderr, "%s\n", message);
    exit(1);
}

static const size_t maxMetadataBytes = 16 * 1024 * 1024;
static const NSUInteger maxMetadataCharacters = 4 * 1024 * 1024;

static NSURL *fileURL(const char *path) {
    NSString *name = [[NSFileManager defaultManager] stringWithFileSystemRepresentation:path length:strlen(path)];
    return [NSURL fileURLWithPath:name];
}

static void printJSON(NSDictionary *value) {
    NSData *json = [NSJSONSerialization dataWithJSONObject:value options:0 error:NULL];
    if (!json) fail("Could not write PDF metadata.");
    if (json.length > maxMetadataBytes) fail("PDF metadata exceeds the supported size limit.");
    if (fwrite(json.bytes, 1, json.length, stdout) != json.length) fail("Could not write PDF metadata.");
}

static int argument(const char *value, int minimum, int maximum) {
    char *end = NULL;
    errno = 0;
    long result = strtol(value, &end, 10);
    if (errno || end == value || *end || result < minimum || result > maximum) fail("Invalid PDF argument.");
    return (int)result;
}

static CGSize pageSize(CGPDFPageRef page) {
    if (!page) fail("PDF page is outside the document.");
    CGRect box = CGPDFPageGetBoxRect(page, kCGPDFCropBox);
    CGFloat width = ceil(CGRectGetWidth(box));
    CGFloat height = ceil(CGRectGetHeight(box));
    if (!isfinite(width) || !isfinite(height) || width < 1 || height < 1 || width > INT_MAX || height > INT_MAX)
        fail("PDF page dimensions are unavailable.");
    if (abs(CGPDFPageGetRotationAngle(page)) % 180 == 90) return CGSizeMake(height, width);
    return CGSizeMake(width, height);
}

static void metadata(CGPDFDocumentRef document) {
    int major, minor;
    CGPDFDocumentGetVersion(document, &major, &minor);
    size_t count = CGPDFDocumentGetNumberOfPages(document);
    NSMutableDictionary *result = [@{
        @"page_count": @(count), @"pdf_version": [NSString stringWithFormat:@"%d.%d", major, minor],
        @"encrypted": CGPDFDocumentIsEncrypted(document) ? @"yes" : @"no"
    } mutableCopy];
    CGPDFDictionaryRef info = CGPDFDocumentGetInfo(document);
    if (info) {
        NSDictionary *keys = @{@"Title": @"title", @"Author": @"author", @"Subject": @"subject",
                               @"Creator": @"creator", @"Producer": @"producer"};
        NSUInteger characters = 0;
        for (NSString *key in keys) {
            CGPDFStringRef text;
            if (CGPDFDictionaryGetString(info, key.UTF8String, &text)) {
                if (CGPDFStringGetLength(text) > maxMetadataBytes) fail("PDF metadata exceeds the supported size limit.");
                NSString *value = CFBridgingRelease(CGPDFStringCopyTextString(text));
                if (value.length > maxMetadataCharacters - characters)
                    fail("PDF metadata exceeds the supported size limit.");
                if (value) {
                    characters += value.length;
                    result[keys[key]] = value;
                }
            }
        }
    }
    if (count) {
        CGSize size = pageSize(CGPDFDocumentGetPage(document, 1));
        result[@"page_size"] = [NSString stringWithFormat:@"%.0f x %.0f pts", size.width, size.height];
    }
    printJSON(result);
}

static void render(CGPDFPageRef page, NSURL *output, int argc, const char **argv) {
    if (argc != 11) fail("Invalid PDF render arguments.");
    CGSize source = pageSize(page);
    int x = argument(argv[5], 0, INT_MAX), y = argument(argv[6], 0, INT_MAX);
    int width = argument(argv[7], 1, INT_MAX), height = argument(argv[8], 1, INT_MAX);
    int pixelsWide = argument(argv[9], 1, 4096), pixelsHigh = argument(argv[10], 1, 4096);
    if ((double)x + width > source.width || (double)y + height > source.height) fail("The viewport is outside the PDF page.");
    CGColorSpaceRef colors = CGColorSpaceCreateWithName(kCGColorSpaceSRGB);
    CGContextRef context = CGBitmapContextCreate(NULL, pixelsWide, pixelsHigh, 8, 0, colors, kCGImageAlphaPremultipliedLast);
    CGColorSpaceRelease(colors);
    if (!context) fail("Could not allocate the PDF preview.");
    CGContextSetRGBFillColor(context, 1, 1, 1, 1);
    CGContextFillRect(context, CGRectMake(0, 0, pixelsWide, pixelsHigh));
    CGContextScaleCTM(context, (CGFloat)pixelsWide / width, (CGFloat)pixelsHigh / height);
    CGContextTranslateCTM(context, -x, -(source.height - y - height));
    CGContextConcatCTM(context, CGPDFPageGetDrawingTransform(page, kCGPDFCropBox,
                            CGRectMake(0, 0, source.width, source.height), 0, true));
    CGContextDrawPDFPage(context, page);
    CGImageRef image = CGBitmapContextCreateImage(context);
    CGContextRelease(context);
    if (!image) fail("Could not render the PDF page.");
    CGImageDestinationRef png = CGImageDestinationCreateWithURL((__bridge CFURLRef)output, CFSTR("public.png"), 1, NULL);
    if (!png) fail("Could not create the PDF preview.");
    CGImageDestinationAddImage(png, image, NULL);
    BOOL success = CGImageDestinationFinalize(png);
    CFRelease(png);
    CGImageRelease(image);
    if (!success) fail("Could not save the PDF preview.");
}

static void createPDF(NSURL *input, NSURL *output) {
    CGImageSourceRef source = CGImageSourceCreateWithURL((__bridge CFURLRef)input, NULL);
    if (!source || CGImageSourceGetCount(source) == 0) fail("Could not decode the image.");
    NSDictionary *properties = CFBridgingRelease(CGImageSourceCopyPropertiesAtIndex(source, 0, NULL));
    double width = [properties[(__bridge NSString *)kCGImagePropertyPixelWidth] doubleValue];
    double height = [properties[(__bridge NSString *)kCGImagePropertyPixelHeight] doubleValue];
    if (!isfinite(width) || !isfinite(height) || width < 1 || height < 1 || width * height > 64.0 * 1024 * 1024)
        fail("The image dimensions exceed the PDF encoding limit.");
    int orientation = [properties[(__bridge NSString *)kCGImagePropertyOrientation] intValue];
    CGImageRef image;
    if (orientation > 1 && orientation <= 8) {
        NSDictionary *options = @{(__bridge NSString *)kCGImageSourceCreateThumbnailFromImageAlways: @YES,
            (__bridge NSString *)kCGImageSourceCreateThumbnailWithTransform: @YES,
            (__bridge NSString *)kCGImageSourceThumbnailMaxPixelSize: @(MAX(width, height))};
        image = CGImageSourceCreateThumbnailAtIndex(source, 0, (__bridge CFDictionaryRef)options);
    } else image = CGImageSourceCreateImageAtIndex(source, 0, NULL);
    CFRelease(source);
    if (!image) fail("Could not decode the image.");
    CGRect box = CGRectMake(0, 0, CGImageGetWidth(image), CGImageGetHeight(image));
    CGContextRef context = CGPDFContextCreateWithURL((__bridge CFURLRef)output, &box, NULL);
    if (!context) fail("Could not create the PDF document.");
    CGPDFContextBeginPage(context, NULL);
    CGContextSetRGBFillColor(context, 1, 1, 1, 1);
    CGContextFillRect(context, box);
    CGContextDrawImage(context, box, image);
    CGPDFContextEndPage(context);
    CGPDFContextClose(context);
    CGContextRelease(context);
    CGImageRelease(image);
}

int main(int argc, const char **argv) {
    @autoreleasepool {
        if (argc < 3) fail("Expected a PDF operation and file.");
        NSURL *input = fileURL(argv[2]);
        if (strcmp(argv[1], "create") == 0 && argc == 4) {
            createPDF(input, fileURL(argv[3]));
            return 0;
        }
        CGPDFDocumentRef document = CGPDFDocumentCreateWithURL((__bridge CFURLRef)input);
        if (!document || !CGPDFDocumentIsUnlocked(document)) fail("Could not open the PDF document.");
        if (strcmp(argv[1], "metadata") == 0 && argc == 3) metadata(document);
        else if (strcmp(argv[1], "page") == 0 && argc == 4) {
            CGSize size = pageSize(CGPDFDocumentGetPage(document, argument(argv[3], 1, INT_MAX)));
            printJSON(@{@"width": @((int)size.width), @"height": @((int)size.height)});
        } else if (strcmp(argv[1], "render") == 0 && argc == 11) {
            render(CGPDFDocumentGetPage(document, argument(argv[3], 1, INT_MAX)), fileURL(argv[4]), argc, argv);
        } else fail("Unknown PDF operation.");
        CGPDFDocumentRelease(document);
    }
    return 0;
}
