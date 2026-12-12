#import "FMProfilesView.h"
#import "FMStyle.h"

// A container that puts its content at the top left of the scroll view.
@interface FMFlippedView : NSView
@end
@implementation FMFlippedView
- (BOOL)isFlipped { return YES; }
@end

// How each popup item is stored: nil for not shared, then these.
static NSArray<NSString *> *FMModes(void) { return @[@"both", @"send", @"receive"]; }
static const NSInteger FMDeleteItem = 5;

@implementation FMProfilesView {
    NSTextField *_intro, *_empty, *_noteLabel;
    NSScrollView *_scroll;
    FMFlippedView *_container;
    NSGridView *_grid;
    NSButton *_auto;
    FMButton *_syncButton;
    NSMutableArray<FMButton *> *_backupButtons;
    NSArray<FMInstance *> *_instances;
    // The profile and instance behind each popup, by its tag.
    NSMutableArray<NSDictionary *> *_cells;
}

- (instancetype)init {
    if ((self = [super init])) {
        self.wantsLayer = YES;
        self.layer.backgroundColor = FMBackground.CGColor;
        self.translatesAutoresizingMaskIntoConstraints = NO;
        _backupButtons = [NSMutableArray array];
        _cells = [NSMutableArray array];
        [self build];
    }
    return self;
}

- (void)build {
    NSTextField *title = FMLabel(@"Profiles", 30, @"SemiBold", FMText);
    _intro = FMLabel(@"Choose how each instance shares each profile. Two-way sends its changes and takes the others'. "
                      "Send only never takes changes in, and Receive only never sends its own. The newest copy of a file wins, "
                      "and syncing works best between instances on the same version.", 14, @"Regular", FMDim);
    _intro.lineBreakMode = NSLineBreakByWordWrapping;
    _intro.maximumNumberOfLines = 0;
    // Until the page is laid out the text has no width to wrap to, and on one line it would stretch the window.
    _intro.preferredMaxLayoutWidth = 400;
    [_intro setContentCompressionResistancePriority:250 forOrientation:NSLayoutConstraintOrientationHorizontal];

    NSView *panel = FMPanel(FMSurface);
    panel.layer.cornerRadius = 8;
    panel.layer.borderWidth = 1;
    panel.layer.borderColor = FMBorder.CGColor;
    _scroll = [NSScrollView new];
    _scroll.hasVerticalScroller = _scroll.hasHorizontalScroller = YES;
    _scroll.autohidesScrollers = YES;
    _scroll.drawsBackground = NO;
    _scroll.translatesAutoresizingMaskIntoConstraints = NO;
    _container = [FMFlippedView new];
    _scroll.documentView = _container;
    _empty = FMLabel(@"No profiles yet. Launch Fuzzy Macro once to create them.", 14, @"Regular", FMDim);
    [panel addSubview:_scroll];
    [panel addSubview:_empty];

    _noteLabel = FMLabel(@"", 13, @"Regular", FMDim);
    [_noteLabel setContentCompressionResistancePriority:250 forOrientation:NSLayoutConstraintOrientationHorizontal];
    _auto = [NSButton checkboxWithTitle:@"" target:self action:@selector(autoChanged:)];
    _auto.attributedTitle = [[NSAttributedString alloc] initWithString:@"Sync when a macro launches or closes" attributes:@{
        NSFontAttributeName: FMType(@"Regular", 13), NSForegroundColorAttributeName: FMText}];
    _auto.translatesAutoresizingMaskIntoConstraints = NO;
    _syncButton = [[FMButton alloc] initWithTitle:@"Sync Now" style:FMButtonQuiet target:self action:@selector(syncNow:)];
    FMButton *doneButton = [[FMButton alloc] initWithTitle:@"Done" style:FMButtonPrimary target:self action:@selector(finish:)];

    for (NSView *view in @[title, _intro, panel, _noteLabel, _auto, _syncButton, doneButton]) [self addSubview:view];
    [NSLayoutConstraint activateConstraints:@[
        [title.topAnchor constraintEqualToAnchor:self.topAnchor constant:62],
        [title.leadingAnchor constraintEqualToAnchor:self.leadingAnchor constant:44],
        [_intro.topAnchor constraintEqualToAnchor:title.bottomAnchor constant:2],
        [_intro.leadingAnchor constraintEqualToAnchor:title.leadingAnchor],
        [_intro.trailingAnchor constraintEqualToAnchor:self.trailingAnchor constant:-44],
        [panel.topAnchor constraintEqualToAnchor:_intro.bottomAnchor constant:22],
        [panel.leadingAnchor constraintEqualToAnchor:title.leadingAnchor],
        [panel.trailingAnchor constraintEqualToAnchor:self.trailingAnchor constant:-44],
        [panel.bottomAnchor constraintEqualToAnchor:_noteLabel.topAnchor constant:-12],
        [_scroll.topAnchor constraintEqualToAnchor:panel.topAnchor constant:1],
        [_scroll.bottomAnchor constraintEqualToAnchor:panel.bottomAnchor constant:-1],
        [_scroll.leadingAnchor constraintEqualToAnchor:panel.leadingAnchor constant:1],
        [_scroll.trailingAnchor constraintEqualToAnchor:panel.trailingAnchor constant:-1],
        [_empty.centerXAnchor constraintEqualToAnchor:panel.centerXAnchor],
        [_empty.centerYAnchor constraintEqualToAnchor:panel.centerYAnchor],
        [_noteLabel.leadingAnchor constraintEqualToAnchor:title.leadingAnchor],
        [_noteLabel.trailingAnchor constraintEqualToAnchor:panel.trailingAnchor],
        [_noteLabel.bottomAnchor constraintEqualToAnchor:doneButton.topAnchor constant:-14],
        [_auto.leadingAnchor constraintEqualToAnchor:title.leadingAnchor],
        [_auto.centerYAnchor constraintEqualToAnchor:doneButton.centerYAnchor],
        [doneButton.trailingAnchor constraintEqualToAnchor:panel.trailingAnchor],
        [doneButton.bottomAnchor constraintEqualToAnchor:self.bottomAnchor constant:-28],
        [doneButton.widthAnchor constraintEqualToConstant:140],
        [doneButton.heightAnchor constraintEqualToConstant:44],
        [_syncButton.trailingAnchor constraintEqualToAnchor:doneButton.leadingAnchor constant:-10],
        [_syncButton.centerYAnchor constraintEqualToAnchor:doneButton.centerYAnchor],
        [_syncButton.widthAnchor constraintEqualToConstant:120],
    ]];
}

// Text wraps to the width it has, which is only known once the view is laid out. The grid scrolls when it's
// bigger than the panel.
- (void)layout {
    [super layout];
    CGFloat width = _intro.frame.size.width;
    if (width > 0 && _intro.preferredMaxLayoutWidth != width) {
        _intro.preferredMaxLayoutWidth = width;
        [super layout];
    }
    [self fitGrid];
}

- (void)fitGrid {
    if (!_grid) return;
    NSSize fit = _grid.fittingSize;
    NSSize room = _scroll.contentSize;
    _grid.frame = NSMakeRect(18, 16, fit.width, fit.height);
    _container.frame = NSMakeRect(0, 0, MAX(room.width, fit.width + 36), MAX(room.height, fit.height + 32));
}

- (BOOL)syncsAutomatically {
    return ![[_launcher settings][@"autoSyncProfiles"] isEqual:@NO];
}

- (void)setBusy:(BOOL)busy {
    _busy = busy;
    _syncButton.enabled = !busy;
    for (FMButton *button in _backupButtons) button.enabled = !busy;
}

- (void)setNote:(NSString *)note {
    _note = [note copy];
    _noteLabel.stringValue = note ?: @"";
}

- (void)reload {
    [_grid removeFromSuperview];
    _grid = nil;
    [_backupButtons removeAllObjects];
    [_cells removeAllObjects];
    _auto.state = self.syncsAutomatically ? NSControlStateValueOn : NSControlStateValueOff;

    NSMutableArray<FMInstance *> *instances = [NSMutableArray array];
    for (FMInstance *instance in [_launcher instances]) {
        if ([[NSFileManager defaultManager] fileExistsAtPath:instance.macroPath]) [instances addObject:instance];
    }
    _instances = instances;
    NSMutableArray<NSSet *> *has = [NSMutableArray array];
    NSMutableSet *all = [NSMutableSet set];
    for (FMInstance *instance in instances) {
        NSSet *names = [NSSet setWithArray:[_launcher profileNamesFor:instance]];
        [has addObject:names];
        [all unionSet:names];
    }
    NSArray<NSString *> *names = [all.allObjects sortedArrayUsingSelector:@selector(localizedCaseInsensitiveCompare:)];
    _empty.hidden = names.count > 0;
    if (!names.count) return;

    NSMutableArray<NSArray<NSView *> *> *rows = [NSMutableArray array];
    NSMutableArray<NSView *> *header = [NSMutableArray arrayWithObject:FMLabel(@"Profile", 12, @"Medium", FMDim)];
    for (NSUInteger i = 0; i < instances.count; i++) {
        NSTextField *name = FMLabel(instances[i].name, 12, @"Medium", FMDim);
        name.lineBreakMode = NSLineBreakByTruncatingTail;
        [name setContentCompressionResistancePriority:250 forOrientation:NSLayoutConstraintOrientationHorizontal];
        FMButton *backup = [[FMButton alloc] initWithTitle:@"" style:FMButtonQuiet target:self action:@selector(showBackup:)];
        backup.icon = @"more";
        backup.toolTip = [NSString stringWithFormat:@"Back up or restore the profiles of %@", instances[i].name];
        backup.tag = (NSInteger)i;
        backup.enabled = !_busy;
        [_backupButtons addObject:backup];
        NSStackView *line = [NSStackView stackViewWithViews:@[name, backup]];
        line.spacing = 4;
        [header addObject:line];
    }
    [rows addObject:header];

    for (NSString *profile in names) {
        NSTextField *label = FMLabel(profile, 14, @"Medium", FMText);
        label.lineBreakMode = NSLineBreakByTruncatingTail;
        NSMutableArray<NSView *> *row = [NSMutableArray arrayWithObject:label];
        for (NSUInteger i = 0; i < instances.count; i++) {
            BOOL present = [has[i] containsObject:profile];
            NSPopUpButton *popup = [[NSPopUpButton alloc] initWithFrame:NSZeroRect pullsDown:NO];
            popup.translatesAutoresizingMaskIntoConstraints = NO;
            popup.font = FMType(@"Regular", 12);
            popup.menu.autoenablesItems = NO;
            [popup addItemsWithTitles:@[present ? @"Not synced" : @"Not there", @"Two-way", @"Send only", @"Receive only"]];
            [popup.menu addItem:[NSMenuItem separatorItem]];
            [popup addItemWithTitle:@"Delete from this instance…"];
            [popup.menu itemAtIndex:FMDeleteItem].enabled = present;
            [popup selectItemAtIndex:[self indexOfMode:[_launcher syncModeOf:profile in:instances[i]]]];
            [popup.widthAnchor constraintEqualToConstant:140].active = YES;
            popup.target = self;
            popup.action = @selector(modeChanged:);
            popup.tag = (NSInteger)_cells.count;
            [_cells addObject:@{@"profile": profile, @"instance": instances[i]}];
            [row addObject:popup];
        }
        [rows addObject:row];
    }

    _grid = [NSGridView gridViewWithViews:rows];
    _grid.rowSpacing = 14;
    _grid.columnSpacing = 18;
    _grid.yPlacement = NSGridCellPlacementCenter;
    [_grid columnAtIndex:0].width = 200;
    for (NSUInteger i = 0; i < instances.count; i++) {
        [_grid columnAtIndex:i + 1].width = 140;
        [_grid cellAtColumnIndex:i + 1 rowIndex:0].xPlacement = NSGridCellPlacementFill;
    }
    [_grid rowAtIndex:0].bottomPadding = 4;
    [_container addSubview:_grid];
    [self fitGrid];
    [self setNeedsLayout:YES];
}

- (NSInteger)indexOfMode:(NSString *)mode {
    NSUInteger found = mode ? [FMModes() indexOfObject:mode] : NSNotFound;
    return found == NSNotFound ? 0 : (NSInteger)found + 1;
}

- (void)modeChanged:(NSPopUpButton *)popup {
    NSDictionary *cell = _cells[(NSUInteger)popup.tag];
    NSString *profile = cell[@"profile"];
    FMInstance *instance = cell[@"instance"];
    NSInteger index = popup.indexOfSelectedItem;
    if (index == FMDeleteItem) {
        [popup selectItemAtIndex:[self indexOfMode:[_launcher syncModeOf:profile in:instance]]];
        if (self.deleteProfile) self.deleteProfile(profile, instance);
        return;
    }
    [_launcher setSyncMode:index > 0 ? FMModes()[(NSUInteger)index - 1] : nil ofProfile:profile in:instance];
    self.note = self.syncsAutomatically ? @"Saved. Profiles sync when a macro launches or closes, or when you press Sync Now."
                                        : @"Saved. Press Sync Now to bring the profiles together.";
}

- (void)autoChanged:(NSButton *)sender {
    NSMutableDictionary *settings = [_launcher settings];
    settings[@"autoSyncProfiles"] = @(sender.state == NSControlStateValueOn);
    [_launcher saveSettings:settings];
}

- (void)syncNow:(id)sender {
    NSString *running = self.runningFolder ? self.runningFolder() : nil;
    _syncButton.enabled = NO;
    self.note = @"Syncing…";
    dispatch_async(dispatch_get_global_queue(QOS_CLASS_UTILITY, 0), ^{
        NSUInteger count = [self->_launcher syncProfilesSkipping:running];
        dispatch_async(dispatch_get_main_queue(), ^{
            self.busy = self->_busy;
            self.note = count == 0 ? @"Everything is up to date."
                      : count == 1 ? @"Updated 1 profile."
                                   : [NSString stringWithFormat:@"Updated %lu profiles.", (unsigned long)count];
        });
    });
}

- (void)showBackup:(FMButton *)button {
    NSMenu *menu = [NSMenu new];
    NSMenuItem *export = [menu addItemWithTitle:@"Export Profiles…" action:@selector(exportItem:) keyEquivalent:@""];
    NSMenuItem *import = [menu addItemWithTitle:@"Import Profiles…" action:@selector(importItem:) keyEquivalent:@""];
    export.target = import.target = self;
    export.tag = import.tag = button.tag;
    [menu popUpMenuPositioningItem:nil atLocation:NSMakePoint(0, button.bounds.size.height + 4) inView:button];
}

- (void)exportItem:(NSMenuItem *)item {
    if (self.exportFrom) self.exportFrom(_instances[(NSUInteger)item.tag]);
}

- (void)importItem:(NSMenuItem *)item {
    if (self.importInto) self.importInto(_instances[(NSUInteger)item.tag]);
}

- (void)finish:(id)sender {
    if (self.done) self.done();
}

@end
