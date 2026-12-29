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
- (void)letGo;
@end

// For all of them at once.
typedef struct { CGFloat size, see; BOOL noSticks, grid; } PadLook;
extern PadLook g_look;

@interface ControlsView : UIView <UIGestureRecognizerDelegate>
@property (nonatomic) int state;   // see app_frame
@property (nonatomic) BOOL typing; // see app_typing
- (void)setLocked:(BOOL)locked;
- (void)setManual:(BOOL)manual;
- (void)setToUse:(BOOL)toUse;
// For the menu:
@property (nonatomic, readonly) NSArray<PadControl *> *shown;
@property (nonatomic) BOOL editing, editsMap;
- (void)refresh;                   // shows and places everything again
- (void)save;
- (void)reset;                     // all as it came
@end

UIColor *rgb(unsigned c, CGFloat alpha);

// The menu to move the controls and change their look (editor.m): over everything, takes all touches.
@interface ControlsEditor : UIView
- (instancetype)initWithControls:(ControlsView *)controls;
@end
