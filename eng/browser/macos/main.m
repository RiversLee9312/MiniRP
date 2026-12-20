#import <Cocoa/Cocoa.h>
#import <CoreFoundation/CoreFoundation.h>
#import <WebKit/WebKit.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <stdatomic.h>
#include <stdbool.h>

static BOOL HTTPURL(NSURL *url) {
    return ([url.scheme isEqualToString:@"http"] || [url.scheme isEqualToString:@"https"]) && url.host.length > 0;
}

static NSURL *AccessURL(NSString *line) {
    if (line.length == 0) return nil;
    NSURL *url = [NSURL URLWithString:line];
    if (![url.scheme isEqualToString:@"http"] || ![url.host isEqualToString:@"127.0.0.1"] ||
        url.port.integerValue < 1024 || url.port.integerValue > 65535 || url.user || url.password || url.query || url.fragment)
        return nil;
    if (![url.path hasPrefix:@"/connect/"] || url.path.length != 73) return nil;
    NSCharacterSet *hex = [NSCharacterSet characterSetWithCharactersInString:@"0123456789abcdef"];
    if ([[url.path substringFromIndex:9] rangeOfCharacterFromSet:hex.invertedSet].location != NSNotFound) return nil;
    return url;
}

static void Alert(NSWindow *window, NSString *detail) {
    NSAlert *alert = [NSAlert new];
    alert.alertStyle = NSAlertStyleWarning;
    alert.messageText = @"MiniRP";
    alert.informativeText = detail;
    if (window) [alert beginSheetModalForWindow:window completionHandler:nil];
    else [alert runModal];
}

static void InstallMenus(void) {
    NSMenu *menu = [NSMenu new];
    NSMenuItem *app = [NSMenuItem new];
    [menu addItem:app];
    app.submenu = [[NSMenu alloc] initWithTitle:@"MiniRP"];
    [app.submenu addItemWithTitle:@"Quit MiniRP" action:@selector(terminate:) keyEquivalent:@"q"];

    NSMenuItem *edit = [NSMenuItem new];
    edit.title = @"Edit";
    [menu addItem:edit];
    edit.submenu = [[NSMenu alloc] initWithTitle:@"Edit"];
    [edit.submenu addItemWithTitle:@"Undo" action:@selector(undo:) keyEquivalent:@"z"];
    [edit.submenu addItemWithTitle:@"Redo" action:@selector(redo:) keyEquivalent:@"Z"];
    [edit.submenu addItem:[NSMenuItem separatorItem]];
    [edit.submenu addItemWithTitle:@"Cut" action:@selector(cut:) keyEquivalent:@"x"];
    [edit.submenu addItemWithTitle:@"Copy" action:@selector(copy:) keyEquivalent:@"c"];
    [edit.submenu addItemWithTitle:@"Paste" action:@selector(paste:) keyEquivalent:@"v"];
    [edit.submenu addItemWithTitle:@"Select All" action:@selector(selectAll:) keyEquivalent:@"a"];

    NSMenuItem *window = [NSMenuItem new];
    window.title = @"Window";
    [menu addItem:window];
    window.submenu = [[NSMenu alloc] initWithTitle:@"Window"];
    [window.submenu addItemWithTitle:@"Close" action:@selector(performClose:) keyEquivalent:@"w"];
    [window.submenu addItemWithTitle:@"Minimize" action:@selector(performMiniaturize:) keyEquivalent:@"m"];
    [window.submenu addItemWithTitle:@"Zoom" action:@selector(performZoom:) keyEquivalent:@""];
    NSApp.windowsMenu = window.submenu;
    NSApp.mainMenu = menu;
}

@interface DownloadDestination : NSObject
@property(nonatomic, strong) NSURL *target;
@property(nonatomic, strong) NSURL *staging;
@property(nonatomic) BOOL replace;
@end
@implementation DownloadDestination
@end

@interface WindowHost : NSObject <NSApplicationDelegate, NSWindowDelegate, WKNavigationDelegate, WKUIDelegate, WKDownloadDelegate>
@property(nonatomic, strong) NSURL *accessURL;
@property(nonatomic, strong) NSWindow *window;
@property(nonatomic, strong) WKWebView *webView;
@property(nonatomic, strong) NSMapTable<WKDownload *, DownloadDestination *> *downloads;
@property(nonatomic) BOOL loaded;
@property(nonatomic) int exitStatus;
- (void)stopWithStatus:(int)status;
- (void)finish;
@end

@implementation WindowHost

- (BOOL)isLocal:(NSURL *)url {
    return [url.scheme isEqualToString:@"http"] && [url.host isEqualToString:self.accessURL.host] &&
        [url.port isEqual:self.accessURL.port] && !url.user && !url.password;
}

- (BOOL)isLocalBlob:(NSURL *)url {
    if (![url.scheme isEqualToString:@"blob"]) return NO;
    return [self isLocal:[NSURL URLWithString:[url.absoluteString substringFromIndex:5]]];
}

- (void)applicationDidFinishLaunching:(NSNotification *)notification {
    InstallMenus();
    self.downloads = [NSMapTable strongToStrongObjectsMapTable];
    WKWebViewConfiguration *configuration = [WKWebViewConfiguration new];
    configuration.websiteDataStore = WKWebsiteDataStore.nonPersistentDataStore;
    self.webView = [[WKWebView alloc] initWithFrame:NSZeroRect configuration:configuration];
    self.webView.navigationDelegate = self;
    self.webView.UIDelegate = self;

    NSRect visible = NSScreen.mainScreen.visibleFrame;
    CGFloat width = visible.size.width > 0 ? MIN(1150, visible.size.width) : 1150;
    CGFloat height = visible.size.height > 0 ? MIN(820, visible.size.height - 40) : 820;
    self.window = [[NSWindow alloc] initWithContentRect:NSMakeRect(0, 0, width, height)
        styleMask:NSWindowStyleMaskTitled | NSWindowStyleMaskClosable | NSWindowStyleMaskMiniaturizable | NSWindowStyleMaskResizable
        backing:NSBackingStoreBuffered defer:NO];
    self.window.title = @"MiniRP";
    self.window.releasedWhenClosed = NO;
    self.window.delegate = self;
    self.window.minSize = NSMakeSize(480, 360);
    self.window.contentView = self.webView;
    [self.window center];
    [self.window makeKeyAndOrderFront:nil];
    [self.window makeFirstResponder:self.webView];
    [NSApp activateIgnoringOtherApps:YES];
    [self.webView loadRequest:[NSURLRequest requestWithURL:self.accessURL]];

}

- (void)stopWithStatus:(int)status {
    if (status != 0) self.exitStatus = status;
    [NSApp stop:nil];
    // NSApplication stops after processing an event. A worker cancellation must wake
    // the event loop even when the user has not interacted with the window.
    NSEvent *wake = [NSEvent otherEventWithType:NSEventTypeApplicationDefined location:NSZeroPoint
        modifierFlags:0 timestamp:0 windowNumber:0 context:nil subtype:0 data1:0 data2:0];
    [NSApp postEvent:wake atStart:YES];
}

- (void)windowWillClose:(NSNotification *)notification { [self stopWithStatus:0]; }

- (NSApplicationTerminateReply)applicationShouldTerminate:(NSApplication *)sender {
    [self stopWithStatus:0];
    return NSTerminateCancel;
}

- (void)finish {
    self.window.delegate = nil;
    self.webView.navigationDelegate = nil;
    self.webView.UIDelegate = nil;
    [self.webView stopLoading];
    for (WKDownload *download in self.downloads.keyEnumerator.allObjects) {
        download.delegate = nil;
        [download cancel:nil];
        DownloadDestination *destination = [self.downloads objectForKey:download];
        [NSFileManager.defaultManager removeItemAtURL:destination.staging error:nil];
    }
    [self.window orderOut:nil];
}

- (BOOL)trustedFrame:(WKFrameInfo *)frame {
    return frame.mainFrame && [self isLocal:frame.request.URL];
}

- (void)webView:(WKWebView *)view decidePolicyForNavigationAction:(WKNavigationAction *)action
        decisionHandler:(void (^)(WKNavigationActionPolicy))reply {
    NSURL *url = action.request.URL;
    BOOL trusted = [self trustedFrame:action.sourceFrame];

    if (action.shouldPerformDownload && trusted && ([self isLocal:url] || [self isLocalBlob:url])) {
        reply(WKNavigationActionPolicyDownload);
        return;
    }
    if (!action.targetFrame) {
        // New-window WebUI links use the system browser. Never hand its loopback access link to another application.
        if (trusted && HTTPURL(url) && ![self isLocal:url]) reply(WKNavigationActionPolicyAllow);
        else reply(WKNavigationActionPolicyCancel);
        return;
    }
    if ([self isLocal:url] || (!action.targetFrame.mainFrame && [url.absoluteString isEqualToString:@"about:blank"])) {
        reply(WKNavigationActionPolicyAllow);
        return;
    }
    if (action.targetFrame.mainFrame && trusted && action.navigationType == WKNavigationTypeLinkActivated && HTTPURL(url))
        [NSWorkspace.sharedWorkspace openURL:url];
    reply(WKNavigationActionPolicyCancel);
}

- (WKWebView *)webView:(WKWebView *)view createWebViewWithConfiguration:(WKWebViewConfiguration *)configuration
        forNavigationAction:(WKNavigationAction *)action windowFeatures:(WKWindowFeatures *)features {
    NSURL *url = action.request.URL;
    if ([self trustedFrame:action.sourceFrame] && HTTPURL(url) && ![self isLocal:url])
        [NSWorkspace.sharedWorkspace openURL:url];
    return nil;
}

- (void)webView:(WKWebView *)view decidePolicyForNavigationResponse:(WKNavigationResponse *)navigation
        decisionHandler:(void (^)(WKNavigationResponsePolicy))reply {
    NSURLResponse *response = navigation.response;
    NSString *disposition = [response isKindOfClass:NSHTTPURLResponse.class]
        ? [(NSHTTPURLResponse *)response valueForHTTPHeaderField:@"Content-Disposition"] : nil;
    if (navigation.forMainFrame && [self isLocal:response.URL] &&
        (!navigation.canShowMIMEType || [disposition.lowercaseString hasPrefix:@"attachment"])) {
        reply(WKNavigationResponsePolicyDownload);
    } else if ([self isLocal:response.URL] || (!navigation.forMainFrame && [response.URL.absoluteString isEqualToString:@"about:blank"])) {
        reply(WKNavigationResponsePolicyAllow);
    } else {
        reply(WKNavigationResponsePolicyCancel);
    }
}

- (void)webView:(WKWebView *)view didFinishNavigation:(WKNavigation *)navigation {
    if (!self.loaded) {
        fputs("MiniRP window ready\n", stderr);
        fflush(stderr);
    }
    self.loaded = YES;
}

- (void)failedNavigation:(NSError *)error {
    if (self.loaded || error.code == NSURLErrorCancelled) return;
    // Do not show NSError URLs, which may contain the one-time connection token.
    NSLog(@"MiniRP could not load the local WebUI.");
    [self stopWithStatus:1];
}

- (void)webView:(WKWebView *)view didFailNavigation:(WKNavigation *)navigation withError:(NSError *)error {
    [self failedNavigation:error];
}

- (void)webView:(WKWebView *)view didFailProvisionalNavigation:(WKNavigation *)navigation withError:(NSError *)error {
    [self failedNavigation:error];
}

- (void)webViewWebContentProcessDidTerminate:(WKWebView *)view {
    [self stopWithStatus:1];
}

- (void)webView:(WKWebView *)view runOpenPanelWithParameters:(WKOpenPanelParameters *)parameters
        initiatedByFrame:(WKFrameInfo *)frame completionHandler:(void (^)(NSArray<NSURL *> *))completion {
    if (![self trustedFrame:frame]) { completion(nil); return; }
    NSOpenPanel *panel = NSOpenPanel.openPanel;
    panel.allowsMultipleSelection = parameters.allowsMultipleSelection;
    panel.canChooseDirectories = parameters.allowsDirectories;
    panel.canChooseFiles = !parameters.allowsDirectories;
    [panel beginSheetModalForWindow:self.window completionHandler:^(NSModalResponse result) {
        completion(result == NSModalResponseOK ? panel.URLs : nil);
    }];
}

- (void)webView:(WKWebView *)view navigationAction:(WKNavigationAction *)action didBecomeDownload:(WKDownload *)download {
    download.delegate = self;
}

- (void)webView:(WKWebView *)view navigationResponse:(WKNavigationResponse *)response didBecomeDownload:(WKDownload *)download {
    download.delegate = self;
}

- (void)download:(WKDownload *)download decideDestinationUsingResponse:(NSURLResponse *)response
        suggestedFilename:(NSString *)filename completionHandler:(void (^)(NSURL *))completion {
    NSSavePanel *panel = NSSavePanel.savePanel;
    panel.nameFieldStringValue = filename.lastPathComponent.length ? filename.lastPathComponent : @"MiniRP";
    panel.canCreateDirectories = YES;
    [panel beginSheetModalForWindow:self.window completionHandler:^(NSModalResponse result) {
        if (result != NSModalResponseOK || !panel.URL) { completion(nil); return; }
        DownloadDestination *destination = [DownloadDestination new];
        destination.target = panel.URL;
        destination.replace = [NSFileManager.defaultManager fileExistsAtPath:destination.target.path];
        destination.staging = [[destination.target URLByDeletingLastPathComponent]
            URLByAppendingPathComponent:[@".minirp-download-" stringByAppendingString:NSUUID.UUID.UUIDString] isDirectory:YES];
        NSError *error = nil;
        if (![NSFileManager.defaultManager createDirectoryAtURL:destination.staging withIntermediateDirectories:NO
            attributes:@{NSFilePosixPermissions: @0700} error:&error]) {
            completion(nil);
            Alert(self.window, @"Could not prepare the download destination.");
            return;
        }
        [self.downloads setObject:destination forKey:download];
        completion([destination.staging URLByAppendingPathComponent:@"download"]);
    }];
}

- (void)download:(WKDownload *)download willPerformHTTPRedirection:(NSHTTPURLResponse *)response
        newRequest:(NSURLRequest *)request decisionHandler:(void (^)(WKDownloadRedirectPolicy))decisionHandler {
    decisionHandler([self isLocal:request.URL] ? WKDownloadRedirectPolicyAllow : WKDownloadRedirectPolicyCancel);
}

- (void)downloadDidFinish:(WKDownload *)download {
    DownloadDestination *destination = [self.downloads objectForKey:download];
    if (!destination) return;
    NSFileManager *files = NSFileManager.defaultManager;
    NSURL *temporary = [destination.staging URLByAppendingPathComponent:@"download"];
    NSError *error = nil;
    BOOL saved = destination.replace && [files fileExistsAtPath:destination.target.path]
        ? [files replaceItemAtURL:destination.target withItemAtURL:temporary backupItemName:nil options:0 resultingItemURL:nil error:&error]
        : [files moveItemAtURL:temporary toURL:destination.target error:&error];
    [files removeItemAtURL:destination.staging error:nil];
    [self.downloads removeObjectForKey:download];
    if (!saved) Alert(self.window, @"Could not save the downloaded file.");
}

- (void)download:(WKDownload *)download didFailWithError:(NSError *)error resumeData:(NSData *)resumeData {
    DownloadDestination *destination = [self.downloads objectForKey:download];
    if (destination) {
        [NSFileManager.defaultManager removeItemAtURL:destination.staging error:nil];
        [self.downloads removeObjectForKey:download];
    }
    if (error.code != NSURLErrorCancelled) Alert(self.window, @"Could not complete the download.");
}

@end

// AppKit objects are only accessed on the original main thread. Stop requests
// arriving before the run loop starts are retained, and later ones are queued.
static WindowHost *activeWindow;
static atomic_bool stopRequested;

__attribute__((visibility("default"))) void minirp_window_stop(void) {
    atomic_store(&stopRequested, true);
    // The AppKit event loop can be waiting for input when the backend stops.
    // Schedule directly in its common run-loop modes and explicitly wake it.
    CFRunLoopRef loop = CFRunLoopGetMain();
    CFRunLoopPerformBlock(loop, kCFRunLoopCommonModes, ^{ [activeWindow stopWithStatus:0]; });
    CFRunLoopWakeUp(loop);
}

__attribute__((visibility("default"))) int minirp_window_run(const char *value) {
    @autoreleasepool {
        if (![NSThread isMainThread] || !value || activeWindow) return 2;
        NSURL *url = AccessURL([NSString stringWithUTF8String:value]);
        if (!url) return 2;
        if (atomic_load(&stopRequested)) return 0;
        [NSApplication sharedApplication];
        [NSApp setActivationPolicy:NSApplicationActivationPolicyRegular];
        WindowHost *host = [WindowHost new];
        host.accessURL = url;
        activeWindow = host;
        NSApp.delegate = host;
        [NSApp run];
        NSApp.delegate = nil;
        activeWindow = nil;
        [host finish];
        return host.exitStatus;
    }
}

__attribute__((visibility("default"))) void minirp_window_error(const char *value) {
    @autoreleasepool {
        if (![NSThread isMainThread]) return;
        [NSApplication sharedApplication];
        [NSApp setActivationPolicy:NSApplicationActivationPolicyRegular];
        [NSApp activateIgnoringOtherApps:YES];
        Alert(nil, value ? [NSString stringWithUTF8String:value] ?: @"Could not open MiniRP." : @"Could not open MiniRP.");
    }
}

#ifdef MINIRP_STANDALONE_WINDOW
int main(int argc, const char *argv[]) {
    @autoreleasepool {
        if (argc != 2) return 2;
        if (strcmp(argv[1], "error") == 0) {
            NSData *data = [NSFileHandle.fileHandleWithStandardInput readDataToEndOfFile];
            NSString *message = [[NSString alloc] initWithData:data encoding:NSUTF8StringEncoding];
            minirp_window_error(message.UTF8String);
            return 0;
        }
        if (strcmp(argv[1], "window") != 0) return 2;
        char buffer[512];
        if (!fgets(buffer, sizeof(buffer), stdin)) return 2;
        NSString *line = [[NSString stringWithUTF8String:buffer] stringByTrimmingCharactersInSet:NSCharacterSet.newlineCharacterSet];
        dispatch_async(dispatch_get_global_queue(QOS_CLASS_UTILITY, 0), ^{
            while (getchar() != EOF) { }
            minirp_window_stop();
        });
        return minirp_window_run(line.UTF8String);
    }
}
#endif
