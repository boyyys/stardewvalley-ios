// The touch controls without the game: in its place a view that counts the touches it gets, and a line
// of text that says what the controls do to it. Finger.m reads that line.
#import "../native/controls.h"

extern void app_frame(int playing, int flags);
extern int app_actions(float *pinch), app_hitting(void), app_editing(void);

static short axes[6];
static unsigned char buttons[15];
static int touches, state, flags, actions, farX, farY;   // far: the most the left stick was pushed
static short real[6];                                    // the pretend controller
static unsigned char realButtons[21];
static int connected;
static int walks, jumps;                                 // how often it was pushed far enough for the game

// Every touch with the time it was made and the time it got here, to tell a slow machine from a mistake.
static FILE *notes;
static void note(NSString *text) {
    if (!notes)
        return;
    fprintf(notes, "%9.3f  %s\n", CACurrentMediaTime(), text.UTF8String);
    fflush(notes);
}
@interface Window : UIWindow
@end
@implementation Window
- (void)sendEvent:(UIEvent *)event {
    for (UITouch *t in event.allTouches) {
        CGPoint p = [t locationInView:nil];
        if (t.phase != UITouchPhaseStationary)
            note([NSString stringWithFormat:@"%@ at %.0f,%.0f in %@, made %.3f s ago", @[@"down", @"moves", @"stays", @"UP", @"CANCELLED"][MIN(t.phase, 4)], p.x, p.y, t.view.class, CACurrentMediaTime() - t.timestamp]);
    }
    [super sendEvent:event];
}
@end

// What controls.m wants from SDL and from jit.m.
int SDL_JoystickAttachVirtual(int type, int a, int b, int hats) { return 0; }
void *SDL_JoystickOpen(int index) { return axes; }
int SDL_JoystickSetVirtualAxis(void *joystick, int axis, short value) {
    if (axis == 0 && value != axes[0]) note([NSString stringWithFormat:@"        walks %d", value / 327]);
    // FNA cuts off 24 %, the game walks from a quarter of the rest: 43 %.
    if (axis == 0 && abs(value) > 14100 && abs(axes[0]) <= 14100) walks++;
    if (axis == 4 && value > 0 && axes[4] <= 0) jumps++;
    axes[axis] = value;
    if (axis == 0 && abs(value) > abs(farX)) farX = value;
    if (axis == 1 && abs(value) > abs(farY)) farY = value;
    return 0;
}
int SDL_JoystickSetVirtualButton(void *joystick, int button, unsigned char value) {
    // As the game: START opens and closes the full map.
    if (button == 6 && value && !buttons[button]) state = state == 3 ? 1 : 3;
    if (button == 7 && value && !buttons[button]) flags ^= 4;
    buttons[button] = value;
    return 0;
}
int SDL_JoystickInstanceID(void *joystick) { return 0; }
void *SDL_GameControllerFromInstanceID(int instance) { return instance ? real : axes; }
short SDL_GameControllerGetAxis(void *c, int axis) { return c == real ? real[axis] : axis >= 4 ? (axes[axis] + 32768) / 2 : axes[axis]; }
unsigned char SDL_GameControllerGetButton(void *c, int button) { return c == real ? realButtons[button] : button < 15 && buttons[button]; }
static UITouch *finger;                                  // on the game itself
static CGPoint fingerAt;
unsigned SDL_GetMouseState(int *x, int *y) {
    NSString *fixed = NSProcessInfo.processInfo.environment[@"FINGER"];     // stays there, for a picture
    static int looks;                                    // not yet when the bag opens
    if (fixed) { CGPoint p = CGPointFromString(fixed); *x = p.x; *y = p.y; return ++looks > 40; }
    if (finger) fingerAt = [finger locationInView:nil];
    *x = fingerAt.x; *y = fingerAt.y;
    return finger != nil;
}
static int (*watching)(void *, void *);
void SDL_AddEventWatch(int (*watch)(void *, void *), void *data) { watching = watch; }
int SDL_PushEvent(void *event) { return 1; }
// The pretend controller: SDL's second.
int SDL_NumJoysticks(void) { return 1 + connected; }
int SDL_JoystickGetDeviceInstanceID(int index) { return index; }
const char *SDL_GameControllerName(void *c) { return "Pretend Controller"; }
extern short app_pad_axis(void *controller, int axis);
extern unsigned char app_pad_button(void *controller, int button);
extern unsigned app_mouse(int *x, int *y);
extern int app_controller(void);
extern void app_outside(int now);
extern void app_present(void *device, void *from, void *to, void *window);
void FNA3D_SwapBuffers(void *device, void *from, void *to, void *window) {}
void FNA3D_GetBackbufferSize(void *device, int *w, int *h) { *w = *h = 0; }
int app_jit_on(void) { return 0; }
NSString *app_jit_why(void) { return @"StikDebug didn't start this app"; }

@interface Game : UIView
@end
@implementation Game
- (void)touchesBegan:(NSSet *)t withEvent:(UIEvent *)e {
    touches++; finger = t.anyObject;
    SDL_GetMouseState(&(int){0}, &(int){0});
    int event[32] = { 0x401, 0, 0, 0, 1, fingerAt.x, fingerAt.y };
    if (watching) watching(NULL, event);
}
- (void)touchesEnded:(NSSet *)t withEvent:(UIEvent *)e { SDL_GetMouseState(&(int){0}, &(int){0}); finger = nil; }
- (void)touchesCancelled:(NSSet *)t withEvent:(UIEvent *)e { finger = nil; }
// Something like a world behind the controls: sky, grass, earth.
- (void)drawRect:(CGRect)r {
    CGFloat w = self.bounds.size.width, h = self.bounds.size.height;
    [[UIColor colorWithRed:0.38 green:0.60 blue:0.90 alpha:1] setFill]; UIRectFill(self.bounds);
    [[UIColor colorWithRed:0.42 green:0.29 blue:0.21 alpha:1] setFill]; UIRectFill(CGRectMake(0, h * 0.62, w, h));
    [[UIColor colorWithRed:0.25 green:0.60 blue:0.28 alpha:1] setFill]; UIRectFill(CGRectMake(0, h * 0.62, w, 10));
}
@end

@interface Test : UIViewController <UIApplicationDelegate>
@property (nonatomic, strong) UIWindow *window;
@end
@implementation Test {
    UILabel *_line;
}
- (BOOL)application:(UIApplication *)a didFinishLaunchingWithOptions:(NSDictionary *)o {
    NSDictionary *env = NSProcessInfo.processInfo.environment;
    if (env[@"FRESH"])
        [NSUserDefaults.standardUserDefaults removeObjectForKey:@"touch controls"];
    if (env[@"NOTES"])
        notes = fopen([env[@"NOTES"] UTF8String], "a");
    note(@"started");
    state = [env[@"STATE"] intValue];
    flags = env[@"FLAGS"] ? [env[@"FLAGS"] intValue] : 8 | 64 | 128 | 256 | 512 | 1024 | 2048 | 4096 | 16384;   // all of use
    self.window = [[Window alloc] initWithFrame:UIScreen.mainScreen.bounds];
    self.window.rootViewController = self;
    [self.window makeKeyAndVisible];
    [[CADisplayLink displayLinkWithTarget:self selector:@selector(frame)] addToRunLoop:NSRunLoop.mainRunLoop forMode:NSRunLoopCommonModes];
    return YES;
}
- (void)loadView {
    self.view = [[Game alloc] init];
    self.view.multipleTouchEnabled = YES;
    self.view.contentMode = UIViewContentModeRedraw;
    _line = [[UILabel alloc] initWithFrame:CGRectMake(300, 2, 420, 9)];
    _line.font = [UIFont systemFontOfSize:7];
    _line.accessibilityIdentifier = @"line";
    [self.view addSubview:_line];
}
- (void)frame {
    static int frames, second;
    frames++;
    if (second != (int)CACurrentMediaTime()) {
        note([NSString stringWithFormat:@"                                                  %d pictures in this second", frames]);
        second = CACurrentMediaTime(); frames = 0;
    }
    // What the game is told by the mouse and by a controller, whichever of the two it asks.
    static int clicks, clickX, clickY, rights; static unsigned mouse;
    int x, y;
    unsigned now_ = app_mouse(&x, &y);
    if (now_ & 1 && !(mouse & 1)) { clicks++; clickX = x; clickY = y; }
    if (now_ & 4 && !(mouse & 4)) { rights++; clickX = x; clickY = y; }
    mouse = now_;
    app_outside(NSProcessInfo.processInfo.environment[@"OUTSIDE"] != nil);
    app_frame(state, flags);
    app_present(NULL, NULL, NULL, NULL);
    NSString *script = NSProcessInfo.processInfo.environment[@"CONTROLLER"];
    if (script) {                                         // seconds: what it does then
        static CFTimeInterval start; if (!start) start = CACurrentMediaTime();
        double t = CACurrentMediaTime() - start;
        connected = t > 3;
        memset(real, 0, sizeof real); memset(realButtons, 0, sizeof realButtons);
        if (t > 3) real[0] = 4000;                       // drifts a little all the time
        if (t > 4 && t < 5) realButtons[0] = 1;          // A
        if (t > 5 && t < 6) real[0] = 20000;             // to the right
        if (t > 6 && t < 7) real[5] = 32767;             // RT
        if (t > 7 && t < 8) realButtons[2] = 1;          // X
        static short was[6]; static unsigned char wasB[21];
        for (int a = 0; a < 6; a++) { short v = app_pad_axis(axes, a); if (abs(v) > 14100 && abs(was[a]) <= 14100) note([NSString stringWithFormat:@"pad axis %d to %d", a, v / 327]); was[a] = v; }
        for (int b = 0; b < 21; b++) { unsigned char v = app_pad_button(axes, b); if (v && !wasB[b]) note([NSString stringWithFormat:@"pad button %d", b]); wasB[b] = v; }
        static int last = -1;
        if (app_controller() != last) note([NSString stringWithFormat:@"controller %d", last = app_controller()]);
    }
    float pinch;
    int now = app_actions(&pinch);
    if (now & 32) { state = state == 2 ? 1 : 2; flags = (flags & ~1) | (state == 2); }
    actions |= now & ~32;
    NSMutableString *held = [NSMutableString string];
    for (int i = 0; i < 15; i++) if (buttons[i]) [held appendFormat:@"%d,", i];
    _line.text = [NSString stringWithFormat:@"state=%d editing=%d touches=%d move=%d/%d farX=%d farY=%d aim=%d/%d jump=%d hitting=%d held=%@ actions=%d walks=%d jumps=%d colour=%d mouse=%d clicks=%d clickX=%d clickY=%d controller=%d rights=%d", state, app_editing(), touches,
        axes[0] / 327, axes[1] / 327, farX / 327, farY / 327, axes[2] / 327, axes[3] / 327, axes[4] > 0, app_hitting(), held, actions, walks, jumps, g_look.colour, mouse & 1, clicks, clickX, clickY, app_controller(), rights];
}
@end

int main(int argc, char **argv) { @autoreleasepool { return UIApplicationMain(argc, argv, nil, @"Test"); } }
