#import "FMProfilesView.h"
#import "FMStyle.h"

// Lays the rows out from the top of the scroll view.
@interface FMFlippedView : NSView
@end
@implementation FMFlippedView
- (BOOL)isFlipped { return YES; }
@end

static const CGFloat FMChipHeight = 28;

// One instance in a profile's row. Clicking it turns syncing on or off, and right-clicking opens its menu.
@interface FMChip : NSView
@property (nonatomic, copy) NSString *title;
// "both", "send", "receive", or nil when it doesn't sync.
@property (nonatomic, copy) NSString *mode;
// Whether the instance has the profile.
@property (nonatomic) BOOL present;
@property (copy) void (^pressed)(void);
@property (copy) NSMenu *(^menuMaker)(void);
- (void)update;
@end

@implementation FMChip {
    BOOL _hover, _down;
}

- (instancetype)init {
    if ((self = [super init])) {
        [self addTrackingArea:[[NSTrackingArea alloc] initWithRect:NSZeroRect
            options:NSTrackingMouseEnteredAndExited | NSTrackingActiveAlways | NSTrackingInVisibleRect owner:self userInfo:nil]];
    }
    return self;
}

- (NSString *)icon {
    if (_mode) return [_mode isEqualToString:@"send"] ? @"up" : [_mode isEqualToString:@"receive"] ? @"down" : @"sync";
    return _present ? nil : @"new";
}

- (NSDictionary *)textAttributes {
    return @{NSFontAttributeName: FMType(@"Medium", 12), NSForegroundColorAttributeName: _mode ? FMHoney : _present ? FMText : FMDim};
}

- (NSSize)fittingSize {
    CGFloat text = ceil([_title sizeWithAttributes:[self textAttributes]].width);
    return NSMakeSize(MIN(text, 160) + ([self icon] ? 46 : 28), FMChipHeight);
}

- (void)update {
    NSString *name = _title;
    self.toolTip = [_mode isEqualToString:@"both"] ? [NSString stringWithFormat:@"%@ sends and takes changes. Click to stop syncing.", name]
                 : [_mode isEqualToString:@"send"] ? [NSString stringWithFormat:@"%@ sends its changes but doesn't take others'. Click to stop syncing.", name]
                 : [_mode isEqualToString:@"receive"] ? [NSString stringWithFormat:@"%@ takes changes but doesn't send its own. Click to stop syncing.", name]
                 : _present ? [NSString stringWithFormat:@"Click to sync %@'s copy.", name]
                            : [NSString stringWithFormat:@"%@ doesn't have this profile. Click to sync it there.", name];
    self.needsDisplay = YES;
}

- (void)drawRect:(NSRect)dirty {
    NSRect box = NSInsetRect(self.bounds, 0.5, 0.5);
    NSBezierPath *pill = [NSBezierPath bezierPathWithRoundedRect:box xRadius:NSHeight(box) / 2 yRadius:NSHeight(box) / 2];
    NSColor *fill = _mode ? FMColor(0xAB8062, _hover ? 0.28 : 0.18) : _hover ? FMSurfaceHover : FMSurface;
    if (_down) fill = [fill blendedColorWithFraction:0.2 ofColor:[NSColor blackColor]] ?: fill;
    [fill setFill];
    [pill fill];
    [(_mode ? FMHoney : FMBorder) setStroke];
    if (!_mode && !_present) {
        CGFloat dash[] = {3, 3};
        [pill setLineDash:dash count:2 phase:0];
    }
    [pill stroke];

    NSDictionary *attributes = [self textAttributes];
    CGFloat x = 14;
    NSString *icon = [self icon];
    if (icon) {
        [FMIconImage(icon, attributes[NSForegroundColorAttributeName]) drawInRect:NSMakeRect(x - 2, round(NSMidY(self.bounds) - 7), 14, 14)
            fromRect:NSZeroRect operation:NSCompositingOperationSourceOver fraction:1 respectFlipped:YES hints:nil];
        x += 18;
    }
    NSMutableParagraphStyle *truncate = [NSMutableParagraphStyle new];
    truncate.lineBreakMode = NSLineBreakByTruncatingTail;
    NSMutableDictionary *text = [attributes mutableCopy];
    text[NSParagraphStyleAttributeName] = truncate;
    CGFloat height = [_title sizeWithAttributes:text].height;
    [_title drawInRect:NSMakeRect(x, round(NSMidY(self.bounds) - height / 2), NSWidth(self.bounds) - x - 14, height) withAttributes:text];
}

- (void)mouseEntered:(NSEvent *)event { _hover = YES; self.needsDisplay = YES; }
- (void)mouseExited:(NSEvent *)event { _hover = NO; self.needsDisplay = YES; }
- (void)mouseDown:(NSEvent *)event { _down = YES; self.needsDisplay = YES; }
- (void)mouseUp:(NSEvent *)event {
    _down = NO;
    self.needsDisplay = YES;
    if (NSPointInRect([self convertPoint:event.locationInWindow fromView:nil], self.bounds) && self.pressed) self.pressed();
}
- (NSMenu *)menuForEvent:(NSEvent *)event { return self.menuMaker ? self.menuMaker() : nil; }
- (BOOL)acceptsFirstMouse:(NSEvent *)event { return YES; }
- (void)resetCursorRects { [self addCursorRect:self.bounds cursor:[NSCursor pointingHandCursor]]; }

- (BOOL)isAccessibilityElement { return YES; }
- (NSAccessibilityRole)accessibilityRole { return NSAccessibilityCheckBoxRole; }
- (NSString *)accessibilityLabel { return _title; }
- (id)accessibilityValue { return @(_mode != nil); }
- (BOOL)accessibilityPerformPress { if (self.pressed) self.pressed(); return YES; }
@end

// A profile's name, what's synced, and a chip for each instance.
@interface FMProfileRow : NSObject
@property (copy) NSString *profile;
@property (strong) NSTextField *name, *status;
@property (strong) NSArray<FMChip *> *chips;
@property (strong) NSView *line;
@end
@implementation FMProfileRow
@end

// "A", "A and B", "A, B and C".
static NSString *FMList(NSArray<NSString *> *names) {
    if (names.count < 2) return names.firstObject ?: @"";
    return [NSString stringWithFormat:@"%@ and %@", [[names subarrayWithRange:NSMakeRange(0, names.count - 1)] componentsJoinedByString:@", "], names.lastObject];
}

@implementation FMProfilesView {
    NSTextField *_intro, *_empty, *_noteLabel;
    NSView *_panel;
    NSLayoutConstraint *_panelHeight;
    NSScrollView *_scroll;
    FMFlippedView *_document;
    NSButton *_auto;
    FMButton *_syncButton, *_backupButton;
    NSArray<FMInstance *> *_instances;
    NSMutableArray<FMProfileRow *> *_rows;
}

- (instancetype)init {
    if ((self = [super init])) {
        self.wantsLayer = YES;
        self.layer.backgroundColor = FMBackground.CGColor;
        self.translatesAutoresizingMaskIntoConstraints = NO;
        _rows = [NSMutableArray array];
        [self build];
    }
    return self;
}

- (void)build {
    NSTextField *title = FMLabel(@"Profiles", 30, @"SemiBold", FMText);
    _intro = FMLabel(@"Click an instance to sync a profile with it. Right-click it for one-way sync or to delete the profile.", 14, @"Regular", FMDim);
    _intro.lineBreakMode = NSLineBreakByWordWrapping;
    _intro.maximumNumberOfLines = 0;
    // Until the page is laid out the text has no width to wrap to, and on one line it would stretch the window.
    _intro.preferredMaxLayoutWidth = 400;
    [_intro setContentCompressionResistancePriority:250 forOrientation:NSLayoutConstraintOrientationHorizontal];
    _backupButton = [[FMButton alloc] initWithTitle:@"Back Up or Restore" style:FMButtonQuiet target:self action:@selector(showBackup:)];
    _backupButton.compact = YES;

    _panel = FMPanel(FMSurface);
    _panel.layer.cornerRadius = 8;
    _panel.layer.borderWidth = 1;
    _panel.layer.borderColor = FMBorder.CGColor;
    _scroll = [NSScrollView new];
    _scroll.hasVerticalScroller = YES;
    _scroll.autohidesScrollers = YES;
    _scroll.drawsBackground = NO;
    _scroll.translatesAutoresizingMaskIntoConstraints = NO;
    _document = [FMFlippedView new];
    _scroll.documentView = _document;
    _empty = FMLabel(@"No profiles yet. Launch Fuzzy Macro once to create them.", 14, @"Regular", FMDim);
    [_panel addSubview:_scroll];
    [_panel addSubview:_empty];

    _noteLabel = FMLabel(@"", 13, @"Regular", FMDim);
    [_noteLabel setContentCompressionResistancePriority:250 forOrientation:NSLayoutConstraintOrientationHorizontal];
    _auto = [NSButton checkboxWithTitle:@"" target:self action:@selector(autoChanged:)];
    _auto.attributedTitle = [[NSAttributedString alloc] initWithString:@"Sync when a macro launches or closes" attributes:@{
        NSFontAttributeName: FMType(@"Regular", 13), NSForegroundColorAttributeName: FMText}];
    _auto.translatesAutoresizingMaskIntoConstraints = NO;
    _syncButton = [[FMButton alloc] initWithTitle:@"Sync Now" style:FMButtonQuiet target:self action:@selector(syncNow:)];

    for (NSView *view in @[title, _backupButton, _intro, _panel, _noteLabel, _auto, _syncButton]) [self addSubview:view];
    // The panel is as tall as its rows, up to the room it has, and scrolls past that.
    _panelHeight = [_panel.heightAnchor constraintEqualToConstant:120];
    // Below the window's hold on its size, so a long list scrolls instead of stretching the window.
    _panelHeight.priority = NSLayoutPriorityDragThatCannotResizeWindow;
    [NSLayoutConstraint activateConstraints:@[
        [title.topAnchor constraintEqualToAnchor:self.topAnchor constant:62],
        [title.leadingAnchor constraintEqualToAnchor:self.leadingAnchor constant:44],
        [_backupButton.trailingAnchor constraintEqualToAnchor:self.trailingAnchor constant:-44],
        [_backupButton.centerYAnchor constraintEqualToAnchor:title.centerYAnchor],
        [title.trailingAnchor constraintLessThanOrEqualToAnchor:_backupButton.leadingAnchor constant:-16],
        [_intro.topAnchor constraintEqualToAnchor:title.bottomAnchor constant:2],
        [_intro.leadingAnchor constraintEqualToAnchor:title.leadingAnchor],
        [_intro.trailingAnchor constraintEqualToAnchor:self.trailingAnchor constant:-44],
        [_panel.topAnchor constraintEqualToAnchor:_intro.bottomAnchor constant:22],
        [_panel.leadingAnchor constraintEqualToAnchor:title.leadingAnchor],
        [_panel.trailingAnchor constraintEqualToAnchor:self.trailingAnchor constant:-44],
        [_panel.bottomAnchor constraintLessThanOrEqualToAnchor:_noteLabel.topAnchor constant:-12],
        _panelHeight,
        [_scroll.topAnchor constraintEqualToAnchor:_panel.topAnchor constant:1],
        [_scroll.bottomAnchor constraintEqualToAnchor:_panel.bottomAnchor constant:-1],
        [_scroll.leadingAnchor constraintEqualToAnchor:_panel.leadingAnchor constant:1],
        [_scroll.trailingAnchor constraintEqualToAnchor:_panel.trailingAnchor constant:-1],
        [_empty.centerXAnchor constraintEqualToAnchor:_panel.centerXAnchor],
        [_empty.centerYAnchor constraintEqualToAnchor:_panel.centerYAnchor],
        [_noteLabel.leadingAnchor constraintEqualToAnchor:title.leadingAnchor],
        [_noteLabel.trailingAnchor constraintEqualToAnchor:_panel.trailingAnchor],
        [_noteLabel.bottomAnchor constraintEqualToAnchor:_syncButton.topAnchor constant:-14],
        [_auto.leadingAnchor constraintEqualToAnchor:title.leadingAnchor],
        [_auto.centerYAnchor constraintEqualToAnchor:_syncButton.centerYAnchor],
        [_syncButton.trailingAnchor constraintEqualToAnchor:_panel.trailingAnchor],
        [_syncButton.bottomAnchor constraintEqualToAnchor:self.bottomAnchor constant:-28],
        [_syncButton.widthAnchor constraintEqualToConstant:120],
    ]];
}

// Text wraps to the width it has, which is only known once the view is laid out.
- (void)layout {
    [super layout];
    CGFloat width = _intro.frame.size.width;
    if (width > 0 && _intro.preferredMaxLayoutWidth != width) {
        _intro.preferredMaxLayoutWidth = width;
        [super layout];
    }
    CGFloat height = [self layoutRows];
    if (_panelHeight.constant != height + 2) {
        _panelHeight.constant = height + 2;
        [super layout];
        [self layoutRows];
    }
}

// Places the rows down the document and returns how tall they are. Each row has its name and what's synced on
// top, and its chips below, wrapping onto more lines when they don't fit.
- (CGFloat)layoutRows {
    if (!_rows.count) return 120;
    // The panel is placed by now, but the scroll view inside it isn't yet. A scroll bar that always shows takes
    // its width from the rows.
    CGFloat width = [NSScrollView contentSizeForFrameSize:NSMakeSize(NSWidth(_panel.frame) - 2, NSHeight(_panel.frame) - 2)
                                  horizontalScrollerClass:nil verticalScrollerClass:[NSScroller class] borderType:NSNoBorder
                                              controlSize:NSControlSizeRegular scrollerStyle:_scroll.scrollerStyle].width;
    CGFloat room = width - 32, y = 0;
    for (FMProfileRow *row in _rows) {
        if (row.line) {
            row.line.frame = NSMakeRect(0, y, width, 1);
            y += 1;
        }
        row.name.frame = NSMakeRect(16, y + 14, room, 20);
        row.status.frame = NSMakeRect(16, y + 36, room, 18);
        CGFloat x = 0, top = y + 64;
        for (FMChip *chip in row.chips) {
            NSSize size = chip.fittingSize;
            size.width = MIN(size.width, room);
            if (x > 0 && x + size.width > room) { x = 0; top += FMChipHeight + 8; }
            chip.frame = NSMakeRect(16 + x, top, size.width, size.height);
            x += size.width + 8;
        }
        y = top + FMChipHeight + 16;
    }
    _document.frame = NSMakeRect(0, 0, width, y);
    return y;
}

- (BOOL)syncsAutomatically {
    return ![[_launcher settings][@"autoSyncProfiles"] isEqual:@NO];
}

- (void)setBusy:(BOOL)busy {
    _busy = busy;
    _syncButton.enabled = _backupButton.enabled = !busy;
}

- (void)setNote:(NSString *)note {
    _note = [note copy];
    _noteLabel.stringValue = note ?: @"";
}

- (void)reload {
    for (NSView *view in [_document.subviews copy]) [view removeFromSuperview];
    [_rows removeAllObjects];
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
    _scroll.hidden = names.count == 0;

    for (NSString *profile in names) {
        FMProfileRow *row = [FMProfileRow new];
        row.profile = profile;
        if (_rows.count) {
            row.line = FMPanel(FMBorder);
            row.line.translatesAutoresizingMaskIntoConstraints = YES;
            [_document addSubview:row.line];
        }
        row.name = FMLabel(profile, 14, @"Medium", FMText);
        row.status = FMLabel(@"", 12, @"Regular", FMDim);
        NSMutableArray<FMChip *> *chips = [NSMutableArray array];
        for (NSUInteger i = 0; i < instances.count; i++) {
            FMInstance *instance = instances[i];
            FMChip *chip = [FMChip new];
            chip.title = instance.name;
            chip.present = [has[i] containsObject:profile];
            __weak FMProfilesView *weakSelf = self;
            __weak FMProfileRow *weakRow = row;
            chip.pressed = ^{
                FMProfilesView *me = weakSelf;
                if (!me) return;
                [me setMode:[me->_launcher syncModeOf:profile in:instance] ? nil : @"both" ofProfile:profile in:instance row:weakRow];
            };
            chip.menuMaker = ^NSMenu *{ return [weakSelf menuFor:profile in:instance row:weakRow]; };
            [chips addObject:chip];
        }
        row.chips = chips;
        for (NSView *view in [@[row.name, row.status] arrayByAddingObjectsFromArray:chips]) {
            view.translatesAutoresizingMaskIntoConstraints = YES;
            [_document addSubview:view];
        }
        [_rows addObject:row];
        [self refresh:row];
    }
    [self setNeedsLayout:YES];
}

// Shows the row's current modes on its chips and says what's synced.
- (void)refresh:(FMProfileRow *)row {
    NSMutableArray<NSString *> *synced = [NSMutableArray array], *holders = [NSMutableArray array];
    for (NSUInteger i = 0; i < _instances.count; i++) {
        FMChip *chip = row.chips[i];
        chip.mode = [_launcher syncModeOf:row.profile in:_instances[i]];
        [chip update];
        if (chip.mode) [synced addObject:_instances[i].name];
        if (chip.present) [holders addObject:_instances[i].name];
    }
    row.status.stringValue = synced.count > 1 ? [@"Synced between " stringByAppendingString:FMList(synced)]
                           : synced.count == 1 ? [NSString stringWithFormat:@"Pick another instance to sync with %@", synced[0]]
                           : holders.count == 1 ? [@"Only in " stringByAppendingString:holders[0]]
                           : [NSString stringWithFormat:@"In %@, not synced", FMList(holders)];
    row.status.toolTip = row.status.stringValue;
}

- (void)setMode:(NSString *)mode ofProfile:(NSString *)profile in:(FMInstance *)instance row:(FMProfileRow *)row {
    if (!row) return;
    [_launcher setSyncMode:mode ofProfile:profile in:instance];
    [self refresh:row];
    self.note = self.syncsAutomatically ? @"Saved. Profiles sync when a macro launches or closes, or when you press Sync Now."
                                        : @"Saved. Press Sync Now to bring the profiles together.";
}

- (NSMenu *)menuFor:(NSString *)profile in:(FMInstance *)instance row:(FMProfileRow *)row {
    NSMenu *menu = [NSMenu new];
    menu.autoenablesItems = NO;
    NSString *current = [_launcher syncModeOf:profile in:instance];
    NSArray *choices = @[@[@"Two-way", @"both"], @[@"Send changes only", @"send"], @[@"Receive changes only", @"receive"], @[@"Don't sync", [NSNull null]]];
    for (NSArray *choice in choices) {
        NSString *mode = choice[1] == [NSNull null] ? nil : choice[1];
        NSMenuItem *item = [menu addItemWithTitle:choice[0] action:@selector(modeItem:) keyEquivalent:@""];
        item.target = self;
        item.state = (mode == current || [mode isEqual:current]) ? NSControlStateValueOn : NSControlStateValueOff;
        item.representedObject = @{@"profile": profile, @"instance": instance, @"row": row, @"mode": choice[1]};
    }
    [menu addItem:[NSMenuItem separatorItem]];
    NSMenuItem *delete = [menu addItemWithTitle:[NSString stringWithFormat:@"Delete from %@…", instance.name] action:@selector(deleteItem:) keyEquivalent:@""];
    delete.target = self;
    delete.enabled = [row.chips[[_instances indexOfObject:instance]] present];
    delete.representedObject = @{@"profile": profile, @"instance": instance};
    return menu;
}

- (void)modeItem:(NSMenuItem *)item {
    NSDictionary *info = item.representedObject;
    NSString *mode = info[@"mode"] == [NSNull null] ? nil : info[@"mode"];
    [self setMode:mode ofProfile:info[@"profile"] in:info[@"instance"] row:info[@"row"]];
}

- (void)deleteItem:(NSMenuItem *)item {
    NSDictionary *info = item.representedObject;
    if (self.deleteProfile) self.deleteProfile(info[@"profile"], info[@"instance"]);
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
        BOOL heldBack = NO;
        NSUInteger count = [self->_launcher syncProfilesSkipping:running heldBack:&heldBack];
        dispatch_async(dispatch_get_main_queue(), ^{
            self.busy = self->_busy;
            NSString *result = count == 1 ? @"Updated 1 profile."
                             : count ? [NSString stringWithFormat:@"Updated %lu profiles.", (unsigned long)count]
                             : heldBack ? @"" : @"Everything is up to date.";
            if (heldBack) result = [result stringByAppendingFormat:@"%@Instances on different builds weren't synced.", count ? @" " : @""];
            self.note = result;
        });
    });
}

- (void)showBackup:(FMButton *)button {
    NSMenu *menu = [NSMenu new];
    for (NSUInteger i = 0; i < _instances.count; i++) {
        NSMenuItem *item = [menu addItemWithTitle:[NSString stringWithFormat:@"Export from %@…", _instances[i].name] action:@selector(exportItem:) keyEquivalent:@""];
        item.target = self;
        item.tag = (NSInteger)i;
    }
    if (_instances.count) [menu addItem:[NSMenuItem separatorItem]];
    for (NSUInteger i = 0; i < _instances.count; i++) {
        NSMenuItem *item = [menu addItemWithTitle:[NSString stringWithFormat:@"Import into %@…", _instances[i].name] action:@selector(importItem:) keyEquivalent:@""];
        item.target = self;
        item.tag = (NSInteger)i;
    }
    if (!_instances.count) [menu addItemWithTitle:@"No instances yet" action:nil keyEquivalent:@""].enabled = NO;
    [menu popUpMenuPositioningItem:nil atLocation:NSMakePoint(0, button.bounds.size.height + 4) inView:button];
}

- (void)exportItem:(NSMenuItem *)item {
    if (self.exportFrom) self.exportFrom(_instances[(NSUInteger)item.tag]);
}

- (void)importItem:(NSMenuItem *)item {
    if (self.importInto) self.importInto(_instances[(NSUInteger)item.tag]);
}

@end
