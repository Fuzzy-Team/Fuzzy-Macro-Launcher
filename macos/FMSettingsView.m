#import "FMSettingsView.h"
#import "FMStyle.h"

// Lays the rows out from the top of the scroll view.
@interface FMSettingsDocument : NSView
@end
@implementation FMSettingsDocument
- (BOOL)isFlipped { return YES; }
@end

@implementation FMSettingsView {
    NSButton *_menuBar, *_background, *_login, *_windowBox, *_restart, *_notifications;
    NSTextField *_environmentDetail;
    FMButton *_checkButton, *_setupButton, *_environmentButton;
}

- (instancetype)initWithLauncher:(FMLauncher *)launcher {
    if ((self = [super init])) {
        _launcher = launcher;
        self.wantsLayer = YES;
        self.layer.backgroundColor = FMBackground.CGColor;
        self.translatesAutoresizingMaskIntoConstraints = NO;
        [self build];
    }
    return self;
}

static NSString *FMShortPath(NSString *path) {
    return [path stringByAbbreviatingWithTildeInPath];
}

- (FMButton *)button:(NSString *)title action:(SEL)action {
    FMButton *button = [[FMButton alloc] initWithTitle:title style:FMButtonQuiet target:self action:action];
    button.compact = YES;
    return button;
}

// A setting's name and what it does on the left, and its control on the right.
- (NSView *)row:(NSString *)title detail:(NSString *)detail control:(NSView *)control label:(NSTextField **)label {
    NSView *row = [NSView new];
    row.translatesAutoresizingMaskIntoConstraints = NO;
    NSTextField *name = FMLabel(title, 14, @"Medium", FMText);
    NSTextField *info = FMLabel(detail, 12, @"Regular", FMDim);
    info.lineBreakMode = NSLineBreakByTruncatingMiddle;
    [info setContentCompressionResistancePriority:250 forOrientation:NSLayoutConstraintOrientationHorizontal];
    control.translatesAutoresizingMaskIntoConstraints = NO;
    [control setContentCompressionResistancePriority:NSLayoutPriorityRequired forOrientation:NSLayoutConstraintOrientationHorizontal];
    for (NSView *view in @[name, info, control]) [row addSubview:view];
    [NSLayoutConstraint activateConstraints:@[
        [name.topAnchor constraintEqualToAnchor:row.topAnchor constant:12],
        [name.leadingAnchor constraintEqualToAnchor:row.leadingAnchor constant:16],
        [name.trailingAnchor constraintLessThanOrEqualToAnchor:control.leadingAnchor constant:-16],
        [info.topAnchor constraintEqualToAnchor:name.bottomAnchor constant:2],
        [info.leadingAnchor constraintEqualToAnchor:name.leadingAnchor],
        [info.trailingAnchor constraintLessThanOrEqualToAnchor:control.leadingAnchor constant:-16],
        [info.bottomAnchor constraintEqualToAnchor:row.bottomAnchor constant:-12],
        [control.trailingAnchor constraintEqualToAnchor:row.trailingAnchor constant:-16],
        [control.centerYAnchor constraintEqualToAnchor:row.centerYAnchor],
    ]];
    if (label) *label = info;
    return row;
}

// A panel of rows with lines between them.
- (NSView *)panel:(NSArray<NSView *> *)rows {
    NSView *panel = FMPanel(FMSurface);
    panel.layer.cornerRadius = 8;
    panel.layer.borderWidth = 1;
    panel.layer.borderColor = FMBorder.CGColor;
    NSMutableArray *views = [NSMutableArray array];
    for (NSView *row in rows) {
        if (views.count) {
            NSView *line = FMPanel(FMBorder);
            [line.heightAnchor constraintEqualToConstant:1].active = YES;
            [views addObject:line];
        }
        [views addObject:row];
    }
    NSStackView *list = [NSStackView stackViewWithViews:views];
    list.orientation = NSUserInterfaceLayoutOrientationVertical;
    list.spacing = 0;
    list.translatesAutoresizingMaskIntoConstraints = NO;
    [panel addSubview:list];
    [NSLayoutConstraint activateConstraints:@[
        [list.topAnchor constraintEqualToAnchor:panel.topAnchor],
        [list.bottomAnchor constraintEqualToAnchor:panel.bottomAnchor],
        [list.leadingAnchor constraintEqualToAnchor:panel.leadingAnchor],
        [list.trailingAnchor constraintEqualToAnchor:panel.trailingAnchor],
    ]];
    for (NSView *view in views) [view.widthAnchor constraintEqualToAnchor:list.widthAnchor].active = YES;
    return panel;
}

- (void)build {
    NSTextField *title = FMLabel(@"Settings", 30, @"SemiBold", FMText);

    _checkButton = [self button:@"Check for Updates" action:@selector(check:)];
    _menuBar = [NSButton checkboxWithTitle:@"" target:self action:@selector(menuBarChanged:)];
    _background = [NSButton checkboxWithTitle:@"" target:self action:@selector(backgroundChanged:)];
    _login = [NSButton checkboxWithTitle:@"" target:self action:@selector(loginChanged:)];
    _windowBox = [NSButton checkboxWithTitle:@"" target:self action:@selector(windowChanged:)];
    _windowBox.enabled = NSProcessInfo.processInfo.operatingSystemVersion.majorVersion >= 13;
    _restart = [NSButton checkboxWithTitle:@"" target:self action:@selector(restartChanged:)];
    _notifications = [NSButton checkboxWithTitle:@"" target:self action:@selector(notificationsChanged:)];
    _setupButton = [self button:@"Open Setup" action:@selector(setup:)];
    _environmentButton = [self button:@"Open" action:@selector(openEnvironment:)];
    NSTextField *environmentDetail = nil;
    NSString *version = [@"Version " stringByAppendingString:_launcher.launcherVersion];
    NSView *panel = [self panel:@[
        [self row:version detail:@"Checks for a newer launcher when it opens." control:_checkButton label:NULL],
        [self row:@"Show status in the menu bar" detail:@"See whether the macro is running, and launch it, without opening this window." control:_menuBar label:NULL],
        [self row:@"Open at startup" detail:@"Opens the launcher when you log in, so schedules still run after a restart." control:_login label:NULL],
        [self row:@"Stay open in the background" detail:@"Keep Remote and schedules active when you close the window. Reopen from the menu bar." control:_background label:NULL],
        [self row:@"Open Fuzzy Macro in a launcher window" detail:(_windowBox.enabled ? @"Downloads Chromium on first use. The launcher moves to the menu bar while it's open." : @"Requires macOS 13 or later.") control:_windowBox label:NULL],
        [self row:@"Restart the macro if it crashes" detail:@"Starts it again 10 seconds after it stops with an error, up to 3 times an hour." control:_restart label:NULL],
        [self row:@"Notifications" detail:@"Tells you when the macro stops with an error and when updates are out." control:_notifications label:NULL],
        [self row:@"Setup" detail:@"Permissions, and finding copies of Fuzzy Macro on this Mac." control:_setupButton label:NULL],
        [self row:@"Launcher folder" detail:FMShortPath(_launcher.root) control:[self button:@"Open" action:@selector(openRoot:)] label:NULL],
        [self row:@"Python environment" detail:@"" control:_environmentButton label:&environmentDetail],
    ]];
    _environmentDetail = environmentDetail;

    // Scrolls when the window is too short for every row.
    NSScrollView *scroll = [NSScrollView new];
    scroll.hasVerticalScroller = YES;
    scroll.autohidesScrollers = YES;
    scroll.drawsBackground = NO;
    scroll.translatesAutoresizingMaskIntoConstraints = NO;
    FMSettingsDocument *document = [FMSettingsDocument new];
    document.translatesAutoresizingMaskIntoConstraints = NO;
    scroll.documentView = document;
    [document addSubview:panel];

    for (NSView *view in @[title, scroll]) [self addSubview:view];
    NSClipView *clip = scroll.contentView;
    [NSLayoutConstraint activateConstraints:@[
        [title.topAnchor constraintEqualToAnchor:self.topAnchor constant:62],
        [title.leadingAnchor constraintEqualToAnchor:self.leadingAnchor constant:44],
        [scroll.topAnchor constraintEqualToAnchor:title.bottomAnchor constant:18],
        [scroll.leadingAnchor constraintEqualToAnchor:self.leadingAnchor],
        [scroll.trailingAnchor constraintEqualToAnchor:self.trailingAnchor],
        [scroll.bottomAnchor constraintEqualToAnchor:self.bottomAnchor],
        [document.topAnchor constraintEqualToAnchor:clip.topAnchor],
        [document.leadingAnchor constraintEqualToAnchor:clip.leadingAnchor],
        [document.widthAnchor constraintEqualToAnchor:clip.widthAnchor],
        [panel.topAnchor constraintEqualToAnchor:document.topAnchor constant:4],
        [panel.bottomAnchor constraintEqualToAnchor:document.bottomAnchor constant:-28],
        [panel.leadingAnchor constraintEqualToAnchor:document.leadingAnchor constant:44],
        [panel.trailingAnchor constraintEqualToAnchor:document.trailingAnchor constant:-44],
    ]];
}

- (void)reload {
    _menuBar.state = self.menuBarOn && self.menuBarOn() ? NSControlStateValueOn : NSControlStateValueOff;
    _background.state = [_launcher boolSetting:@"stayOpen" fallback:NO] ? NSControlStateValueOn : NSControlStateValueOff;
    _login.state = _launcher.opensAtLogin ? NSControlStateValueOn : NSControlStateValueOff;
    _windowBox.state = [_launcher boolSetting:@"launcherWindow" fallback:NO] ? NSControlStateValueOn : NSControlStateValueOff;
    _restart.state = [_launcher boolSetting:@"restartOnCrash" fallback:YES] ? NSControlStateValueOn : NSControlStateValueOff;
    _notifications.state = [_launcher boolSetting:@"notifications" fallback:YES] ? NSControlStateValueOn : NSControlStateValueOff;
    // attributesOfItemAtPath also finds a link whose target is gone.
    BOOL exists = [[NSFileManager defaultManager] attributesOfItemAtPath:_launcher.environmentPath error:nil] != nil;
    _environmentDetail.stringValue = exists ? [FMShortPath(_launcher.environmentPath) stringByAppendingString:@", shared by every instance and run_macro"]
                                            : [FMShortPath(_launcher.environmentPath) stringByAppendingString:@" isn't there yet. Launching an instance downloads it."];
    _environmentButton.enabled = exists;
}

- (void)setBusy:(BOOL)busy {
    _busy = busy;
    _checkButton.enabled = _setupButton.enabled = !busy;
}

- (void)menuBarChanged:(NSButton *)box {
    if (self.toggleMenuBar) self.toggleMenuBar();
}

- (void)backgroundChanged:(NSButton *)box {
    [_launcher setBoolSetting:@"stayOpen" to:box.state == NSControlStateValueOn];
}

- (void)loginChanged:(NSButton *)box {
    _launcher.opensAtLogin = box.state == NSControlStateValueOn;
}

- (void)windowChanged:(NSButton *)box {
    [_launcher setBoolSetting:@"launcherWindow" to:box.state == NSControlStateValueOn];
}

- (void)restartChanged:(NSButton *)box {
    [_launcher setBoolSetting:@"restartOnCrash" to:box.state == NSControlStateValueOn];
}

- (void)notificationsChanged:(NSButton *)box {
    [_launcher setBoolSetting:@"notifications" to:box.state == NSControlStateValueOn];
}

- (void)check:(id)sender {
    if (self.checkForUpdates) self.checkForUpdates();
}

- (void)setup:(id)sender {
    if (self.openSetup) self.openSetup();
}

- (void)openRoot:(id)sender {
    [[NSWorkspace sharedWorkspace] openURL:[NSURL fileURLWithPath:_launcher.root]];
}

- (void)openEnvironment:(id)sender {
    [[NSWorkspace sharedWorkspace] openURL:[NSURL fileURLWithPath:_launcher.environmentPath]];
}

@end
