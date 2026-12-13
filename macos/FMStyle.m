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

static NSBezierPath *FMPoly(BOOL close, int count, const CGFloat *xy) {
    NSBezierPath *path = [NSBezierPath bezierPath];
    [path moveToPoint:NSMakePoint(xy[0], xy[1])];
    for (int i = 1; i < count; i++) [path lineToPoint:NSMakePoint(xy[2 * i], xy[2 * i + 1])];
    if (close) [path closePath];
    return path;
}
// Points as x, y pairs on the icon's 16 by 16 grid.
#define FMLines(...) ({ CGFloat p[] = {__VA_ARGS__}; FMPoly(NO, sizeof(p) / sizeof(p[0]) / 2, p); })

static void FMStroke(NSBezierPath *path) {
    path.lineWidth = 1.4;
    path.lineCapStyle = NSLineCapStyleRound;
    path.lineJoinStyle = NSLineJoinStyleRound;
    [path stroke];
}

static NSBezierPath *FMBox(CGFloat x, CGFloat y, CGFloat w, CGFloat h, CGFloat radius) {
    return [NSBezierPath bezierPathWithRoundedRect:NSMakeRect(x, y, w, h) xRadius:radius yRadius:radius];
}

// The line icons on the buttons, drawn here since SF Symbols only exist from macOS 11.
NSImage *FMIconImage(NSString *name, NSColor *color) {
    return [NSImage imageWithSize:NSMakeSize(16, 16) flipped:NO drawingHandler:^BOOL(NSRect rect) {
        [color setStroke];
        [color setFill];
        if ([name isEqualToString:@"profiles"]) {
            FMStroke([NSBezierPath bezierPathWithOvalInRect:NSMakeRect(5.5, 8.5, 5, 5)]);
            NSBezierPath *shoulders = [NSBezierPath bezierPath];
            [shoulders appendBezierPathWithArcWithCenter:NSMakePoint(8, 2.5) radius:5.5 startAngle:0 endAngle:180];
            [shoulders closePath];
            FMStroke(shoulders);
        } else if ([name isEqualToString:@"more"]) {
            for (CGFloat x = 3.5; x < 13; x += 4.5) [[NSBezierPath bezierPathWithOvalInRect:NSMakeRect(x - 1.3, 6.7, 2.6, 2.6)] fill];
        } else if ([name isEqualToString:@"copy"]) {
            FMStroke(FMBox(2.5, 2.5, 8, 8, 1.5));
            FMStroke(FMLines(5.5, 12.5, 5.5, 13.5, 13.5, 13.5, 13.5, 5.5, 12.5, 5.5));
        } else if ([name isEqualToString:@"save"]) {
            FMStroke(FMLines(2.5, 8, 2.5, 2.5, 13.5, 2.5, 13.5, 8));
            FMStroke(FMLines(8, 13, 8, 5.5));
            FMStroke(FMLines(5, 8.5, 8, 5.5, 11, 8.5));
        } else if ([name isEqualToString:@"bug"]) {
            FMStroke([NSBezierPath bezierPathWithOvalInRect:NSMakeRect(5, 2, 6, 8.5)]);
            FMStroke([NSBezierPath bezierPathWithOvalInRect:NSMakeRect(6.5, 11, 3, 3)]);
            for (int side = 0; side < 2; side++) {
                CGFloat s = side ? -1 : 1, x = side ? 16 : 0;
                FMStroke(FMLines(x + s * 5.2, 9, x + s * 2.5, 10.3));
                FMStroke(FMLines(x + s * 5, 6.3, x + s * 2, 6.3));
                FMStroke(FMLines(x + s * 5.2, 4, x + s * 2.5, 2.7));
            }
        } else if ([name isEqualToString:@"trash"]) {
            FMStroke(FMLines(2.5, 12.5, 13.5, 12.5));
            FMStroke(FMLines(6, 12.5, 6, 14, 10, 14, 10, 12.5));
            FMStroke(FMLines(4, 12.5, 4.8, 2.5, 11.2, 2.5, 12, 12.5));
            FMStroke(FMLines(6.5, 5, 6.5, 10));
            FMStroke(FMLines(9.5, 5, 9.5, 10));
        } else if ([name isEqualToString:@"new"]) {
            FMStroke(FMLines(8, 2.5, 8, 13.5));
            FMStroke(FMLines(2.5, 8, 13.5, 8));
        } else if ([name isEqualToString:@"settings"]) {
            FMStroke(FMLines(2, 11, 6, 11));
            FMStroke(FMLines(11, 11, 14, 11));
            FMStroke([NSBezierPath bezierPathWithOvalInRect:NSMakeRect(6, 8.5, 5, 5)]);
            FMStroke(FMLines(2, 5, 7.5, 5));
            FMStroke(FMLines(12.5, 5, 14, 5));
            FMStroke([NSBezierPath bezierPathWithOvalInRect:NSMakeRect(7.5, 2.5, 5, 5)]);
        } else if ([name isEqualToString:@"check"]) {
            FMStroke(FMLines(3, 8.5, 6.5, 5, 13, 11.5));
        } else if ([name isEqualToString:@"sync"]) {
            FMStroke(FMLines(2.5, 10.5, 13, 10.5));
            FMStroke(FMLines(10.5, 13, 13, 10.5, 10.5, 8));
            FMStroke(FMLines(13.5, 5.5, 3, 5.5));
            FMStroke(FMLines(5.5, 8, 3, 5.5, 5.5, 3));
        } else if ([name isEqualToString:@"up"]) {
            FMStroke(FMLines(8, 2.5, 8, 13));
            FMStroke(FMLines(4.5, 9.5, 8, 13, 11.5, 9.5));
        } else if ([name isEqualToString:@"down"]) {
            FMStroke(FMLines(8, 13.5, 8, 3));
            FMStroke(FMLines(4.5, 6.5, 8, 3, 11.5, 6.5));
        }
        return YES;
    }];
}

// Nav buttons draw their icon and then their title from the left edge.
@interface FMButtonCell : NSButtonCell
@end

@implementation FMButtonCell
- (void)drawInteriorWithFrame:(NSRect)frame inView:(NSView *)view {
    if ([(FMButton *)view style] != FMButtonNav) return [super drawInteriorWithFrame:frame inView:view];
    NSImage *image = self.image;
    [image drawInRect:NSMakeRect(NSMinX(frame) + 12, round(NSMidY(frame) - 8), 16, 16) fromRect:NSZeroRect
            operation:NSCompositingOperationSourceOver fraction:1 respectFlipped:YES hints:nil];
    NSAttributedString *title = self.attributedTitle;
    NSSize size = title.size;
    [title drawAtPoint:NSMakePoint(NSMinX(frame) + 40, round(NSMidY(frame) - size.height / 2))];
}
@end

@implementation FMButton {
    BOOL _hover;
}

+ (Class)cellClass { return [FMButtonCell class]; }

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
    } else if (_style == FMButtonNav) {
        fill = _selected ? FMColor(0xAB8062, 0.15) : _hover && self.enabled ? FMSurfaceHover : [NSColor clearColor];
        ink = _selected ? FMHoney : FMText;
        border = [NSColor clearColor];
    } else {
        fill = _hover && self.enabled ? FMSurfaceHover : FMSurface;
        ink = _style == FMButtonDangerous ? FMDanger : FMText;
    }
    if (self.isHighlighted) fill = [fill blendedColorWithFraction:0.2 ofColor:[NSColor blackColor]] ?: fill;
    self.layer.backgroundColor = fill.CGColor;
    self.layer.borderColor = border.CGColor;
    if (_style == FMButtonNav) {
        self.image = _icon ? FMIconImage(_icon, ink) : nil;
        self.attributedTitle = [[NSAttributedString alloc] initWithString:self.title attributes:@{
            NSFontAttributeName: FMType(@"Medium", 13), NSForegroundColorAttributeName: ink}];
        return;
    }
    if (_icon) {
        self.attributedTitle = [NSAttributedString new];
        self.image = FMIconImage(_icon, ink);
        self.imagePosition = NSImageOnly;
        self.imageScaling = NSImageScaleNone;
        return;
    }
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
- (void)setSelected:(BOOL)selected { _selected = selected; [self restyle]; }
- (void)setIcon:(NSString *)icon { _icon = [icon copy]; [self restyle]; [self invalidateIntrinsicContentSize]; }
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
    if (_style == FMButtonNav) return NSMakeSize(NSViewNoIntrinsicMetric, 36);
    if (_icon) return NSMakeSize(38, 30);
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
