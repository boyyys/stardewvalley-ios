// The touch controls without the game: in its place a view that counts the touches it gets, and a line
// of text that says what the controls do to it. Finger.m reads that line.
#import "../native/controls.h"

extern void app_frame(int playing, int flags);
extern int app_actions(float *pinch), app_hitting(void), app_editing(void);

static short axes[6];
static unsigned char buttons[15];
static int touches, state, flags, actions, farX, farY;   // far: the most the left stick was pushed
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
    if (axis == 0 && abs(value) > 8192 && abs(axes[0]) <= 8192) walks++;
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
void *SDL_GameControllerFromInstanceID(int instance) { return NULL; }
short SDL_GameControllerGetAxis(void *controller, int axis) { return 0; }
unsigned char SDL_GameControllerGetButton(void *controller, int button) { return 0; }
unsigned SDL_GetMouseState(int *x, int *y) { return 0; }
int app_jit_on(void) { return 0; }
NSString *app_jit_why(void) { return @"StikDebug didn't start this app"; }

@interface Game : UIView
@end
@implementation Game
- (void)touchesBegan:(NSSet *)t withEvent:(UIEvent *)e { touches++; }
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
    flags = env[@"FLAGS"] ? [env[@"FLAGS"] intValue] : 8 | 64 | 128 | 256 | 512 | 1024 | 2048 | 4096;   // all of use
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
    app_frame(state, flags);
    float pinch;
    int now = app_actions(&pinch);
    if (now & 32) { state = state == 2 ? 1 : 2; flags = (flags & ~1) | (state == 2); }
    actions |= now & ~32;
    NSMutableString *held = [NSMutableString string];
    for (int i = 0; i < 15; i++) if (buttons[i]) [held appendFormat:@"%d,", i];
    _line.text = [NSString stringWithFormat:@"state=%d editing=%d touches=%d move=%d/%d farX=%d farY=%d aim=%d/%d jump=%d hitting=%d held=%@ actions=%d walks=%d jumps=%d colour=%d", state, app_editing(), touches,
        axes[0] / 327, axes[1] / 327, farX / 327, farY / 327, axes[2] / 327, axes[3] / 327, axes[4] > 0, app_hitting(), held, actions, walks, jumps, g_look.colour];
}
@end

int main(int argc, char **argv) { @autoreleasepool { return UIApplicationMain(argc, argv, nil, @"Test"); } }
