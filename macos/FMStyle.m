#import "FMStyle.h"
#import <QuartzCore/QuartzCore.h>

NSColor *FMColor(uint32_t rgb, CGFloat alpha) {
    return [NSColor colorWithSRGBRed:((rgb >> 16) & 255) / 255.0 green:((rgb >> 8) & 255) / 255.0
                                blue:(rgb & 255) / 255.0 alpha:alpha];
}

NSFont *FMType(NSString *weight, CGFloat size) {
    NSFont *font = [NSFont fontWithName:[@"Poppins-" stringByAppendingString:weight] size:size];
    return font ?: ([weight isEqualToString:@"Regular"] ? [NSFont systemFontOfSize:size] : [NSFont boldSystemFontOfSize:size]);
}

NSTextField *FMLabel(NSString *text, CGFloat size, NSString *weight, NSColor *color) {
    NSTextField *label = [NSTextField labelWithString:text];
    label.font = FMType(weight, size);
    label.textColor = color;
    label.lineBreakMode = NSLineBreakByTruncatingTail;
    label.translatesAutoresizingMaskIntoConstraints = NO;
    return label;
}

NSView *FMPanel(NSColor *color) {
    NSView *view = [NSView new];
    view.wantsLayer = YES;
    view.layer.backgroundColor = color.CGColor;
    view.translatesAutoresizingMaskIntoConstraints = NO;
    return view;
}

@implementation FMButton {
    BOOL _hover;
}

- (instancetype)initWithTitle:(NSString *)title style:(FMButtonStyle)style target:(id)target action:(SEL)action {
    if ((self = [super init])) {
        _style = style;
        self.bordered = NO;
        self.wantsLayer = YES;
        self.focusRingType = NSFocusRingTypeNone;
        self.layer.cornerRadius = style == FMButtonPrimary ? 10 : 8;
        self.layer.borderWidth = style == FMButtonPrimary ? 0 : 1;
        self.translatesAutoresizingMaskIntoConstraints = NO;
        self.target = target;
        self.action = action;
        self.title = title;
        [self addTrackingArea:[[NSTrackingArea alloc] initWithRect:NSZeroRect
            options:NSTrackingMouseEnteredAndExited | NSTrackingActiveAlways | NSTrackingInVisibleRect owner:self userInfo:nil]];
    }
    return self;
}

- (void)restyle {
    NSColor *fill, *ink, *border = FMBorder;
    if (_style == FMButtonPrimary) {
        BOOL lit = _hover && self.enabled;
        fill = _running ? (lit ? FMColor(0xF46A6A, 1) : FMDanger) : (lit ? FMHoneyHover : FMHoney);
        ink = _running ? [NSColor whiteColor] : FMBackground;
    } else {
        fill = _hover && self.enabled ? FMSurfaceHover : FMSurface;
        ink = _style == FMButtonDangerous ? FMDanger : FMText;
    }
    if (self.isHighlighted) fill = [fill blendedColorWithFraction:0.2 ofColor:[NSColor blackColor]] ?: fill;
    self.layer.backgroundColor = fill.CGColor;
    self.layer.borderColor = border.CGColor;
    NSMutableParagraphStyle *center = [NSMutableParagraphStyle new];
    center.alignment = NSTextAlignmentCenter;
    self.attributedTitle = [[NSAttributedString alloc] initWithString:self.title attributes:@{
        NSFontAttributeName: FMType(_style == FMButtonPrimary ? @"SemiBold" : @"Medium", _compact ? 12 : _style == FMButtonPrimary ? 17 : 13),
        NSForegroundColorAttributeName: ink,
        NSParagraphStyleAttributeName: center,
    }];
}

- (void)setTitle:(NSString *)title { [super setTitle:title]; [self restyle]; [self invalidateIntrinsicContentSize]; }
- (void)setRunning:(BOOL)running { _running = running; [self restyle]; }
- (void)setCompact:(BOOL)compact { _compact = compact; [self restyle]; [self invalidateIntrinsicContentSize]; }
- (void)setHighlighted:(BOOL)highlighted { [super setHighlighted:highlighted]; [self restyle]; }
- (void)setEnabled:(BOOL)enabled {
    [super setEnabled:enabled];
    self.alphaValue = enabled ? 1 : 0.4;
    [self restyle];
}
- (void)mouseEntered:(NSEvent *)event { _hover = YES; [self restyle]; }
- (void)mouseExited:(NSEvent *)event { _hover = NO; [self restyle]; }
- (BOOL)acceptsFirstMouse:(NSEvent *)event { return YES; }
- (void)resetCursorRects { [self addCursorRect:self.bounds cursor:[NSCursor pointingHandCursor]]; }
- (NSSize)intrinsicContentSize {
    if (_compact) return NSMakeSize(ceil(self.attributedTitle.size.width) + 28, 30);
    return NSMakeSize(NSViewNoIntrinsicMetric, _style == FMButtonPrimary ? 54 : 38);
}
@end

@implementation FMProgressBar {
    CALayer *_fill;
    BOOL _animating;
    CGFloat _slideWidth;
}

- (instancetype)init {
    if ((self = [super init])) {
        self.wantsLayer = YES;
        self.translatesAutoresizingMaskIntoConstraints = NO;
        self.layer.backgroundColor = FMSurfaceHover.CGColor;
        self.layer.cornerRadius = 3;
        self.layer.masksToBounds = YES;
        _fill = [CALayer layer];
        _fill.backgroundColor = FMHoney.CGColor;
        _fill.cornerRadius = 3;
        [self.layer addSublayer:_fill];
    }
    return self;
}

- (NSSize)intrinsicContentSize { return NSMakeSize(NSViewNoIntrinsicMetric, 6); }

- (void)layout {
    [super layout];
    CGFloat width = self.bounds.size.width, height = self.bounds.size.height;
    [CATransaction begin];
    [CATransaction setDisableActions:YES];
    _fill.frame = CGRectMake(0, 0, _indeterminate ? width * 0.3 : width * MIN(MAX(_doubleValue, 0), 100) / 100, height);
    [CATransaction commit];
    [self slide];
}

- (void)setDoubleValue:(double)value { _doubleValue = value; [self setNeedsLayout:YES]; }
- (void)setIndeterminate:(BOOL)indeterminate { _indeterminate = indeterminate; [self setNeedsLayout:YES]; }

// The slide spans the bar's width, which isn't known while the bar is hidden, so layout starts it.
- (void)startAnimation:(id)sender {
    _animating = YES;
    [self setNeedsLayout:YES];
}

- (void)stopAnimation:(id)sender {
    _animating = NO;
    _slideWidth = 0;
    [_fill removeAnimationForKey:@"slide"];
}

- (void)slide {
    CGFloat width = self.bounds.size.width;
    if (!_animating || !width || width == _slideWidth) return;
    _slideWidth = width;
    CABasicAnimation *slide = [CABasicAnimation animationWithKeyPath:@"position.x"];
    slide.fromValue = @(-width * 0.15);
    slide.toValue = @(width * 1.15);
    slide.duration = 1.3;
    slide.repeatCount = HUGE_VALF;
    [_fill addAnimation:slide forKey:@"slide"];
}
@end
