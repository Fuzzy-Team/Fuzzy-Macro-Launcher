#import <Cocoa/Cocoa.h>
#import "FMWindowController.h"

@interface FMAppDelegate : NSObject <NSApplicationDelegate>
@property (strong) FMWindowController *controller;
@end

@implementation FMAppDelegate {
    // A link that opened the launcher, held until the window is ready.
    NSURL *_pendingLink;
}

static NSMenuItem *FMMenu(NSString *title, NSArray<NSMenuItem *> *items) {
    NSMenuItem *item = [[NSMenuItem alloc] initWithTitle:title action:nil keyEquivalent:@""];
    item.submenu = [[NSMenu alloc] initWithTitle:title];
    for (NSMenuItem *child in items) [item.submenu addItem:child];
    return item;
}

static NSMenuItem *FMItem(NSString *title, SEL action, NSString *key) {
    return [[NSMenuItem alloc] initWithTitle:title action:action keyEquivalent:key];
}

// Links arrive as an Apple event, which has to be handled from before launching ends to catch the one that
// opened the launcher.
- (void)applicationWillFinishLaunching:(NSNotification *)notification {
    [[NSAppleEventManager sharedAppleEventManager] setEventHandler:self andSelector:@selector(openLink:reply:)
                                                     forEventClass:kInternetEventClass andEventID:kAEGetURL];
}

- (void)openLink:(NSAppleEventDescriptor *)event reply:(NSAppleEventDescriptor *)reply {
    NSURL *url = [NSURL URLWithString:[event paramDescriptorForKeyword:keyDirectObject].stringValue ?: @""];
    if (!url) return;
    if (self.controller) [self.controller openLink:url];
    else _pendingLink = url;
}

- (NSMenu *)applicationDockMenu:(NSApplication *)sender {
    return [self.controller dockMenu];
}

- (void)applicationDidFinishLaunching:(NSNotification *)notification {
    NSString *name = @"Fuzzy Macro Launcher";
    NSMenu *menu = [NSMenu new];
    [menu addItem:FMMenu(name, @[
        FMItem([@"About " stringByAppendingString:name], @selector(orderFrontStandardAboutPanel:), @""),
        FMItem(@"Settings…", @selector(showSettings:), @","),
        FMItem(@"Setup…", @selector(showSetup:), @""),
        FMItem(@"Check for Launcher Updates…", @selector(checkLauncherUpdates:), @""),
        FMItem(@"Show Status in Menu Bar", @selector(toggleMenuBar:), @""),
        [NSMenuItem separatorItem],
        FMItem([@"Hide " stringByAppendingString:name], @selector(hide:), @"h"),
        [NSMenuItem separatorItem],
        FMItem([@"Quit " stringByAppendingString:name], @selector(terminate:), @"q"),
    ])];
    // Text fields only get copy and paste through these menu items.
    [menu addItem:FMMenu(@"Edit", @[
        FMItem(@"Undo", @selector(undo:), @"z"),
        FMItem(@"Redo", @selector(redo:), @"Z"),
        [NSMenuItem separatorItem],
        FMItem(@"Cut", @selector(cut:), @"x"),
        FMItem(@"Copy", @selector(copy:), @"c"),
        FMItem(@"Paste", @selector(paste:), @"v"),
        FMItem(@"Select All", @selector(selectAll:), @"a"),
    ])];
    [menu addItem:FMMenu(@"Window", @[
        FMItem(@"Minimize", @selector(performMiniaturize:), @"m"),
        FMItem(@"Close", @selector(performClose:), @"w"),
    ])];
    NSApp.mainMenu = menu;

    self.controller = [FMWindowController new];
    if (![self.controller stayOpen] || ![NSProcessInfo.processInfo.arguments containsObject:@"--login"]) {
        [self.controller showWindow:nil];
        [NSApp activateIgnoringOtherApps:YES];
    } else {
        [self.controller runInMenuBar];
    }
    if (_pendingLink) [self.controller openLink:_pendingLink];
    _pendingLink = nil;
}

- (BOOL)applicationShouldTerminateAfterLastWindowClosed:(NSApplication *)sender {
    return ![self.controller stayOpen];
}

- (BOOL)applicationShouldHandleReopen:(NSApplication *)sender hasVisibleWindows:(BOOL)visible {
    if (!visible) [self.controller showWindow:nil];
    return YES;
}

- (NSApplicationTerminateReply)applicationShouldTerminate:(NSApplication *)sender {
    return [self.controller shouldQuit] ? NSTerminateNow : NSTerminateCancel;
}

@end

int main(int argc, const char *argv[]) {
    @autoreleasepool {
        // The window's type, Poppins, ships inside the app.
        for (NSURL *font in [[NSBundle mainBundle] URLsForResourcesWithExtension:@"ttf" subdirectory:@"Fonts"]) {
            CTFontManagerRegisterFontsForURL((__bridge CFURLRef)font, kCTFontManagerScopeProcess, NULL);
        }
        NSApplication *app = [NSApplication sharedApplication];
        FMAppDelegate *delegate = [FMAppDelegate new];
        app.delegate = delegate;
        [app run];
    }
    return 0;
}
