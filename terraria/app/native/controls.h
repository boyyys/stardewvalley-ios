// What the touch controls (controls.m) and the menu that changes them (editor.m) share.
#import <UIKit/UIKit.h>

// A stick or a button, and what the player changed about it. Its frame stays as large as it is drawn
// for; the size he chose is a transform.
@interface PadControl : UIView
@property (nonatomic, copy) NSString *key, *name, *about;   // for saving, and to show in the menu
@property (nonatomic) BOOL isStick, isNeeded;               // needed: can't be taken away
@property (nonatomic) CGPoint home;                         // where it is by itself
@property (nonatomic) BOOL moved, off;
@property (nonatomic) CGPoint place;                        // where he put it, 0 to 1 of the screen
@property (nonatomic) CGFloat factor, see;                  // its size, 1 is as drawn; 0 is not see-through
@property (nonatomic, strong) NSNumber *colour;             // 0xRRGGBB, or nil: the one for all
@property (nonatomic) int uses;                             // shown only while one of these is possible (see app_frame); 0: always
@property (nonatomic) BOOL always;                          // the player wants it there all the time
- (void)letGo;
- (void)paint:(unsigned)colour;
@end

// For all of them at once.
typedef struct {
    CGFloat size, see;
    BOOL noSticks, grid;
    unsigned colour;
    BOOL onlyUsable;               // buttons come and go with what the game allows
    CGFloat dead;                  // how far a stick is pushed before it does anything, 0 to 1
    BOOL upJumps;                  // pushing the left stick up jumps,
    CGFloat jumpAt;                // from this far up, 0 to 1
    BOOL gamesLayout;              // of a real controller: Terraria's own instead of A to jump
    BOOL magnifier;                // see loupe.m
} PadLook;
extern PadLook g_look;
#define BLUE 0x3F5297              // the game's panels: the colour it all comes in

@interface ControlsView : UIView <UIGestureRecognizerDelegate>
@property (nonatomic) int state;   // see app_frame
@property (nonatomic) BOOL typing; // see app_typing
- (void)setLocked:(BOOL)locked;
- (void)setManual:(BOOL)manual;
- (void)setToUse:(BOOL)toUse;
- (void)setPossible:(int)uses;
// For the menu:
@property (nonatomic, readonly) NSArray<PadControl *> *shown, *all;
@property (nonatomic) BOOL editing, editsMap;
- (void)refresh;                   // shows and places everything again
- (void)save;
- (void)reset;                     // all as it came
@end

UIColor *rgb(unsigned c, CGFloat alpha);
int app_controller(void);          // a real one: 1 connected, 2 in use
NSString *controller_name(void);
BOOL app_magnifies(CGPoint *finger, BOOL *reach);   // whether a finger builds or digs now, and where
BOOL controls_point_in_bag(void);                    // and whether that is in the inventory
CGFloat app_inset(void);
void controls_drawn(void);                      // a picture went to the screen
UIView *controls_place(void);                       // the view they are in

// The menu to move the controls and change their look (editor.m): over everything, takes all touches.
@interface ControlsEditor : UIView
- (instancetype)initWithControls:(ControlsView *)controls;
@end
