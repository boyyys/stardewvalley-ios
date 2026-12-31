// The magnifier: while a finger builds or digs, or points in the inventory, a round glass above it shows
// what is under it, larger, with a plus where it points; red where the player can't reach. What a touch does
// then: controls.m, building() and in_bag().
//
// The picture is copied on the graphics chip: just before the game's finished picture goes to the screen
// (FNA3D_SwapBuffers, see pinvoke_override in main.m) the part under the finger is drawn into a small
// layer of its own, which UIKit cuts round and puts on top. The game's own drawing isn't touched.
#import "controls.h"
#import <OpenGLES/EAGL.h>
#import <OpenGLES/ES3/gl.h>

#define WIDE 140.0                 // points
#define LARGER 2.2
#define ABOVE 48.0                 // from the finger to its lower rim

typedef struct FNA3D_Device FNA3D_Device;
typedef struct FNA3D_Rect FNA3D_Rect;
extern void FNA3D_SwapBuffers(FNA3D_Device *device, FNA3D_Rect *from, FNA3D_Rect *to, void *window);
extern void FNA3D_GetBackbufferSize(FNA3D_Device *device, int *w, int *h);

@interface Glass : UIView
@end
@implementation Glass
+ (Class)layerClass { return CAEAGLLayer.class; }
@end

@interface Loupe : UIView
@end
@implementation Loupe {
    Glass *_glass;
    CAShapeLayer *_plus, *_under;
    GLuint _frame, _buffer;
    int _pixels;
    CGPoint _middle;               // of what it shows, in points of the screen
}
static CAShapeLayer *line(CGFloat width, UIColor *colour) {
    CAShapeLayer *l = [CAShapeLayer layer];
    l.fillColor = nil;
    l.lineWidth = width;
    l.strokeColor = colour.CGColor;
    l.actions = @{ @"path": NSNull.null, @"strokeColor": NSNull.null };
    return l;
}
- (instancetype)init {
    self = [super initWithFrame:CGRectMake(0, 0, WIDE, WIDE)];
    self.userInteractionEnabled = NO;
    self.hidden = YES;
    self.accessibilityIdentifier = @"magnifier";
    UIView *round = [[UIView alloc] initWithFrame:self.bounds];
    round.layer.cornerRadius = WIDE / 2;
    round.clipsToBounds = YES;
    round.backgroundColor = rgb(0x26336B, 1);
    [self addSubview:round];
    _glass = [[Glass alloc] initWithFrame:self.bounds];
    _glass.contentScaleFactor = UIScreen.mainScreen.scale;
    _glass.layer.opaque = YES;
    _glass.hidden = YES;
    [round addSubview:_glass];
    CGRect rim = CGRectInset(self.bounds, 1, 1);
    CAShapeLayer *dark = line(7, rgb(0x14183A, 1)), *light = line(3, rgb(0xFFD84D, 1));
    dark.path = light.path = [UIBezierPath bezierPathWithOvalInRect:rim].CGPath;
    _under = line(7, rgb(0x14183A, 0.9));
    _plus = line(3, UIColor.whiteColor);
    for (CALayer *l in @[_under, _plus, dark, light])
        [self.layer addSublayer:l];
    return self;
}
- (void)at:(CGPoint)finger reach:(BOOL)reach {
    CGSize all = self.superview.bounds.size;
    CGFloat r = WIDE / 2, x = finger.x, y = finger.y - ABOVE - r;
    if (y < r + 6) {                             // no room above: beside it, towards the middle
        y = MAX(r + 6, finger.y);
        x += (finger.x < all.width / 2 ? 1 : -1) * (r + ABOVE + 14);
    }
    if (controls_point_in_bag()) {               // a place of its own, right of the slots: it must not cover others
        CGPoint free = CGPointMake(app_inset() + 600 * all.height / 720 + 14 + r, 66 + r);
        if (hypot(finger.x - free.x, finger.y - free.y) > r + 30) { x = free.x; y = free.y; }
    }
    self.center = CGPointMake(MAX(r + 6, MIN(all.width - r - 6, x)), MIN(all.height - r - 6, y));
    // At the edge of the screen the plus moves out of the middle instead of showing nothing.
    CGFloat half = r / LARGER;
    _middle = CGPointMake(MAX(half, MIN(all.width - half, finger.x)), MAX(half, MIN(all.height - half, finger.y)));
    CGFloat px = r + (finger.x - _middle.x) * LARGER, py = r + (finger.y - _middle.y) * LARGER;
    UIBezierPath *plus = [UIBezierPath bezierPath];
    for (int i = 0; i < 4; i++) {
        CGFloat dx = i == 0 ? 1 : i == 1 ? -1 : 0, dy = i == 2 ? 1 : i == 3 ? -1 : 0;
        [plus moveToPoint:CGPointMake(px + dx * 5, py + dy * 5)];
        [plus addLineToPoint:CGPointMake(px + dx * 21, py + dy * 21)];
    }
    _under.path = _plus.path = plus.CGPath;
    _plus.strokeColor = (reach ? UIColor.whiteColor : rgb(0xFF4A4A, 1)).CGColor;
}
- (void)drawFrom:(FNA3D_Device *)device {
    EAGLContext *context = EAGLContext.currentContext;
    int w = 0, h = 0;
    FNA3D_GetBackbufferSize(device, &w, &h);
    if (!context || w <= 0 || h <= 0)
        return;
    // FNA3D remembers what it last set, so everything has to be as it was afterwards.
    GLint reads, draws, keeps;
    glGetIntegerv(GL_READ_FRAMEBUFFER_BINDING, &reads);
    glGetIntegerv(GL_DRAW_FRAMEBUFFER_BINDING, &draws);
    glGetIntegerv(GL_RENDERBUFFER_BINDING, &keeps);
    GLboolean cuts = glIsEnabled(GL_SCISSOR_TEST);
    if (cuts) glDisable(GL_SCISSOR_TEST);
    if (!_frame) {
        CAEAGLLayer *layer = (CAEAGLLayer *)_glass.layer;
        layer.drawableProperties = @{ kEAGLDrawablePropertyRetainedBacking: @NO, kEAGLDrawablePropertyColorFormat: kEAGLColorFormatRGBA8 };
        glGenFramebuffers(1, &_frame);
        glGenRenderbuffers(1, &_buffer);
        glBindRenderbuffer(GL_RENDERBUFFER, _buffer);
        [context renderbufferStorage:GL_RENDERBUFFER fromDrawable:layer];
        glGetRenderbufferParameteriv(GL_RENDERBUFFER, GL_RENDERBUFFER_WIDTH, &_pixels);
        glBindFramebuffer(GL_DRAW_FRAMEBUFFER, _frame);
        glFramebufferRenderbuffer(GL_DRAW_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_RENDERBUFFER, _buffer);
        GLenum good = glCheckFramebufferStatus(GL_DRAW_FRAMEBUFFER);
        printf("[app] magnifier: %d pixels, %s\n", _pixels, good == GL_FRAMEBUFFER_COMPLETE ? "ready" : "NOT ready");
        if (good != GL_FRAMEBUFFER_COMPLETE) _pixels = 0;
    }
    if (_pixels > 0) {
        CGFloat scale = w / self.superview.bounds.size.width, half = WIDE / 2 / LARGER * scale;
        CGFloat x = _middle.x * scale, y = h - _middle.y * scale;           // counted from below
        glBindFramebuffer(GL_READ_FRAMEBUFFER, draws);
        glBindFramebuffer(GL_DRAW_FRAMEBUFFER, _frame);
        glBlitFramebuffer(MAX(0, x - half), MAX(0, y - half), MIN(w, x + half), MIN(h, y + half), 0, 0, _pixels, _pixels, GL_COLOR_BUFFER_BIT, GL_NEAREST);
        glBindRenderbuffer(GL_RENDERBUFFER, _buffer);
        [context presentRenderbuffer:GL_RENDERBUFFER];
        _glass.hidden = NO;
        static BOOL told;
        if (!told) { told = YES; printf("[app] magnifier: first picture, GL error %d, from %d x %d\n", glGetError(), w, h); }
    }
    glBindRenderbuffer(GL_RENDERBUFFER, keeps);
    glBindFramebuffer(GL_READ_FRAMEBUFFER, reads);
    glBindFramebuffer(GL_DRAW_FRAMEBUFFER, draws);
    if (cuts) glEnable(GL_SCISSOR_TEST);
}
@end

// In place of FNA3D_SwapBuffers, for every picture.
void app_present(FNA3D_Device *device, FNA3D_Rect *from, FNA3D_Rect *to, void *window) {
    static Loupe *loupe;
    CGPoint finger;
    BOOL reach, on = app_magnifies(&finger, &reach);
    if (on && !loupe && controls_place()) {
        loupe = [[Loupe alloc] init];
        [controls_place() addSubview:loupe];
    }
    if (on) {
        [loupe at:finger reach:reach];
        [loupe drawFrom:device];
    }
    if (loupe && loupe.hidden == on)
        loupe.hidden = !on;
    FNA3D_SwapBuffers(device, from, to, window);
    controls_drawn();
}
