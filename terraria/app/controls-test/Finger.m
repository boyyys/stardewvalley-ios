// A finger on the touch controls and on the menu that changes them, in a simulated iPhone.
// Pictures go to the folder in PICTURES.
#import <XCTest/XCTest.h>

@interface Finger : XCTestCase
@end

@implementation Finger {
    XCUIApplication *_app;
    NSDictionary *_more;           // for the app's environment
}
- (NSString *)folder {
    NSString *folder = NSProcessInfo.processInfo.environment[@"PICTURES"] ?: @"/tmp/controls-pictures";
    [NSFileManager.defaultManager createDirectoryAtPath:folder withIntermediateDirectories:YES attributes:nil error:nil];
    return folder;
}
- (void)start:(int)state fresh:(BOOL)fresh { [self start:state fresh:fresh flags:-1]; }
- (void)start:(int)state fresh:(BOOL)fresh flags:(int)flags {
    self.continueAfterFailure = YES;
    XCUIDevice.sharedDevice.orientation = UIDeviceOrientationLandscapeLeft;
    _app = [[XCUIApplication alloc] init];
    NSMutableDictionary *env = [@{ @"STATE": @(state).stringValue, @"NOTES": [[self folder] stringByAppendingString:@"/touches.txt"] } mutableCopy];
    if (fresh) env[@"FRESH"] = @"1";
    if (flags >= 0) env[@"FLAGS"] = @(flags).stringValue;
    [env addEntriesFromDictionary:_more ?: @{}];
    _app.launchEnvironment = env;
    [_app launch];
    [NSThread sleepForTimeInterval:1.5];
}
- (void)picture:(NSString *)name {
    [NSThread sleepForTimeInterval:0.4];
    [XCUIScreen.mainScreen.screenshot.PNGRepresentation writeToFile:[[self folder] stringByAppendingFormat:@"/%@.png", name] atomically:YES];
}
- (int)value:(NSString *)name {
    NSString *line = _app.staticTexts[@"line"].label;
    NSRange r = [line rangeOfString:[name stringByAppendingString:@"="]];
    XCTAssertNotEqual(r.location, NSNotFound, @"%@ in %@", name, line);
    return r.location == NSNotFound ? -999 : [line substringFromIndex:NSMaxRange(r)].intValue;
}
// Waits for it: on a slow machine the line may still be a moment behind the finger.
- (void)expect:(NSString *)name is:(int)wanted why:(NSString *)why {
    int now = 0;
    for (int i = 0; i < 12 && (now = [self value:name]) != wanted; i++)
        [NSThread sleepForTimeInterval:0.25];
    XCTAssertEqual(now, wanted, @"%@: %@", name, why);
}
- (XCUIElement *)control:(NSString *)key { return [_app descendantsMatchingType:XCUIElementTypeAny][key]; }
- (CGPoint)middle:(NSString *)key {
    CGRect f = [self control:key].frame;
    return CGPointMake(CGRectGetMidX(f), CGRectGetMidY(f));
}
- (XCUICoordinate *)at:(CGPoint)p {
    return [[_app coordinateWithNormalizedOffset:CGVectorMake(0, 0)] coordinateWithOffset:CGVectorMake(p.x, p.y)];
}
- (void)drag:(CGPoint)from by:(CGVector)by {
    [[self at:from] pressForDuration:0.1 thenDragToCoordinate:[self at:CGPointMake(from.x + by.dx, from.y + by.dy)]
                             withVelocity:XCUIGestureVelocityDefault thenHoldForDuration:0.3];
}
- (void)press:(NSString *)button { [_app.buttons[button] tap]; [NSThread sleepForTimeInterval:0.4]; }

- (void)test1Playing {
    [self start:1 fresh:YES];
    [self picture:@"01 playing"];
    [[self at:[self middle:@"heal"]] tap];
    [self expect:@"actions" is:1 why:@"heal"];
    [[self at:[self middle:@"cursor"]] tap];
    [self picture:@"02 cross instead of circle"];
    [self expect:@"touches" is:0 why:@""];
    [[self at:CGPointMake(480, 200)] tap];
    [self expect:@"touches" is:1 why:@"beside the controls a touch is the game's"];
    [[self at:[self middle:@"map"]] tap];
    [self expect:@"state" is:3 why:@""];
    [self picture:@"03 full map"];
    [[self at:[self middle:@"map"]] tap];
    [[self at:[self middle:@"bag"]] tap];
    [self expect:@"state" is:2 why:@""];
    [self picture:@"04 bag open"];
}

- (void)test2Menu {
    [self start:0 fresh:YES];
    [self picture:@"05 in the menus"];
    [[self at:[self middle:@"edit"]] tap];
    [self expect:@"editing" is:1 why:@""];
    [self picture:@"06 the menu to change the controls"];
    int before = [self value:@"touches"];

    CGPoint jump = [self middle:@"jump"];
    [self drag:jump by:CGVectorMake(-60, -110)];
    CGPoint now = [self middle:@"jump"];
    XCTAssertEqualWithAccuracy(now.x, jump.x - 60, 8);
    XCTAssertEqualWithAccuracy(now.y, jump.y - 110, 8);
    [self picture:@"07 jump moved"];
    CGFloat wide = [self control:@"jump"].frame.size.width;
    [_app.sliders[@"size"] adjustToNormalizedSliderPosition:0.75];
    XCTAssertGreaterThan([self control:@"jump"].frame.size.width, wide * 1.3);
    [_app.sliders[@"see-through"] adjustToNormalizedSliderPosition:0.6];
    [self picture:@"08 jump larger and see-through"];
    [self press:@"Color"];
    [self press:@"color 5"];
    [self picture:@"08b jump red"];
    [self press:@"All controls"];
    [self press:@"color 2"];
    [self expect:@"colour" is:0x3C8A46 why:@"green for all"];
    [self picture:@"08c all green, jump red"];
    [_app.sliders[@"any color"] adjustToNormalizedSliderPosition:0.8];
    XCTAssertNotEqual([self value:@"colour"], 0x3C8A46);
    [self picture:@"08d any color"];
    [self press:@"color 1"];
    [self press:@"Look"];

    [[self at:[self middle:@"mana"]] tap];
    [self press:@"Hide"];
    [self picture:@"09 mana hidden"];
    [[self at:[self middle:@"aim"]] tap];
    [self press:@"Joysticks"];
    [self picture:@"10 a stick"];
    [self press:@"Invisible joysticks"];
    [self press:@"All controls"];
    [self picture:@"11 joysticks invisible"];
    CGPoint panel = [self middle:@"panel"], bag = [self middle:@"bag"];     // it covers the bag's button now
    XCTAssertTrue(CGRectContainsPoint([self control:@"panel"].frame, bag));
    [self drag:CGPointMake(panel.x, panel.y - 34) by:CGVectorMake(0, 170)];
    XCTAssertGreaterThan([self middle:@"panel"].y, panel.y + 120);
    [self drag:bag by:CGVectorMake(60, 0)];
    [self picture:@"11b panel dragged away, bag moved"];
    XCTAssertEqualWithAccuracy([self middle:@"bag"].x, bag.x + 60, 8);
    [self press:@"All controls"];
    [self press:@"Map buttons"];
    CGPoint zoom = [self middle:@"zoom in"];
    [self drag:zoom by:CGVectorMake(-90, 0)];
    [self picture:@"12 map buttons"];
    XCTAssertEqualWithAccuracy([self middle:@"zoom in"].x, zoom.x - 90, 8);
    [self press:@"Done"];
    [self expect:@"editing" is:0 why:@""];
    [self expect:@"touches" is:before why:@"nothing of this reached the game"];
    [self expect:@"actions" is:0 why:@""];
    [self expect:@"jump" is:0 why:@""];

    // Started again: all as he left it, and the sticks work without being seen.
    [_app terminate];
    [self start:1 fresh:NO];
    [self picture:@"13 after starting again"];
    [self expect:@"colour" is:0x2B8A94 why:@"the color is remembered"];
    XCTAssertEqualWithAccuracy([self middle:@"jump"].x, now.x, 2);
    XCTAssertEqualWithAccuracy([self middle:@"jump"].y, now.y, 2);
    XCTAssertFalse([self control:@"mana"].exists);
    CGPoint stick = [self middle:@"move"];
    [self drag:stick by:CGVectorMake(60, 0)];
    XCTAssertGreaterThan([self value:@"farX"], 95, @"to the right, all the way");
    XCTAssertLessThan(abs([self value:@"farY"]), 15);
    [self expect:@"move" is:0 why:@"let go"];
    [[self at:CGPointMake(stick.x, stick.y - 60)] pressForDuration:0.3];
    XCTAssertLessThan([self value:@"farY"], -60, @"landing near the edge is a push that way");
    [self expect:@"touches" is:0 why:@"an invisible stick keeps its touches"];
}

// Push and let go, over and over: a stick must never stay pushed.
- (void)test0LetGo {
    [self start:1 fresh:YES];
    CGPoint stick = [self middle:@"move"];
    for (int i = 0; i < 12; i++) {
        [self drag:stick by:i % 2 ? CGVectorMake(-60, 0) : CGVectorMake(60, 0)];
        [self expect:@"move" is:0 why:@"let go"];
    }
}

// Only what is possible is there; in the menu everything is.
- (void)test4Usable {
    NSArray *come = @[@"hook", @"mount", @"cursor", @"attack", @"lock", @"heal", @"mana", @"buffs"], *stay = @[@"move", @"aim", @"jump", @"previous", @"next", @"bag", @"map"];
    [self start:1 fresh:YES flags:256 | 128];
    [self picture:@"17 only healing and the mount possible"];
    for (NSString *key in come)
        XCTAssertEqual([self control:key].exists, [key isEqualToString:@"heal"] || [key isEqualToString:@"mount"], @"%@", key);
    for (NSString *key in stay)
        XCTAssertTrue([self control:key].exists, @"%@", key);
    [[self at:[self middle:@"bag"]] tap];
    [self expect:@"state" is:2 why:@""];
    [[self at:[self middle:@"edit"]] tap];
    [self expect:@"editing" is:1 why:@""];
    for (NSString *key in come)
        XCTAssertTrue([self control:key].exists, @"%@ in the menu", key);
    [[self at:[self middle:@"lock"]] tap];
    [self picture:@"18 lock on, only when usable"];
    [self press:@"Always show"];
    [self press:@"Done"];
    [[self at:[self middle:@"bag"]] tap];
    [self expect:@"state" is:1 why:@""];
    XCTAssertTrue([self control:@"lock"].exists);
    XCTAssertFalse([self control:@"mana"].exists);
    [[self at:[self middle:@"bag"]] tap];
    [self expect:@"state" is:2 why:@""];
    [[self at:[self middle:@"edit"]] tap];
    [self press:@"Hide unusable"];
    [self press:@"Done"];
    [[self at:[self middle:@"bag"]] tap];
    [self expect:@"state" is:1 why:@""];
    for (NSString *key in come)
        XCTAssertTrue([self control:key].exists, @"%@ with all shown", key);
}

// Up on the left stick jumps, standing and walking; how far, and the dead zone, are his to choose.
- (void)test5JumpWithTheStick {
    [self start:1 fresh:YES];
    CGPoint stick = [self middle:@"move"];
    [self drag:stick by:CGVectorMake(0, -60)];
    [self expect:@"jumps" is:1 why:@"straight up"];
    [self expect:@"jump" is:0 why:@"let go"];
    [self drag:stick by:CGVectorMake(60, -10)];
    [self expect:@"walks" is:1 why:@"to the side"];
    [self expect:@"jumps" is:1 why:@"walking isn't jumping"];
    [self drag:stick by:CGVectorMake(45, -45)];
    [self expect:@"jumps" is:2 why:@"up while walking"];
    [self expect:@"walks" is:2 why:@"and still walking"];
    [[self at:[self middle:@"bag"]] tap];
    [self expect:@"state" is:2 why:@""];
    [[self at:[self middle:@"edit"]] tap];
    [self press:@"Joysticks"];
    [self picture:@"19 joysticks"];
    [_app.sliders[@"dead zone"] adjustToNormalizedSliderPosition:1];
    [_app.sliders[@"jump at"] adjustToNormalizedSliderPosition:1];
    [self picture:@"20 large dead zone, jump only at the top"];
    [self press:@"Done"];
    [[self at:[self middle:@"bag"]] tap];
    [self expect:@"state" is:1 why:@""];
    [self drag:stick by:CGVectorMake(45, -45)];
    [self expect:@"walks" is:3 why:@"walks"];
    [self expect:@"jumps" is:2 why:@"not far enough up now"];
    [self drag:stick by:CGVectorMake(26, 0)];
    [self expect:@"walks" is:3 why:@"inside the dead zone"];
    [self drag:stick by:CGVectorMake(0, -60)];
    [self expect:@"jumps" is:3 why:@"all the way up"];
    // At a rope up climbs.
    [_app terminate];
    [self start:1 fresh:YES flags:32];
    [self drag:stick by:CGVectorMake(0, -60)];
    XCTAssertLessThan([self value:@"farY"], -90);
    [self expect:@"jumps" is:0 why:@"climbs instead"];
}

// With a block in hand: a tap uses it once, sliding only aims, resting goes on.
- (void)test6Magnifier {
    [self start:1 fresh:YES];
    CGPoint at = CGPointMake(480, 220);
    [[self at:at] tap];
    [self expect:@"clicks" is:1 why:@"a tap"];
    XCTAssertEqualWithAccuracy([self value:@"clickX"], at.x, 3);
    XCTAssertEqualWithAccuracy([self value:@"clickY"], at.y, 3);
    [self expect:@"mouse" is:0 why:@"only for a moment"];
    [self drag:CGPointMake(400, 180) by:CGVectorMake(90, 40)];
    [self expect:@"clicks" is:2 why:@"once, where it left"];
    XCTAssertEqualWithAccuracy([self value:@"clickX"], 490, 6);
    XCTAssertEqualWithAccuracy([self value:@"clickY"], 220, 6);
    [[self at:at] pressForDuration:1.2];
    [self expect:@"clicks" is:3 why:@"held down once"];
    [self expect:@"mouse" is:0 why:@"let go"];
    [[self at:CGPointMake(120, 24)] tap];
    [self expect:@"clicks" is:4 why:@"the hotbar's taps as they are"];
    [_app terminate];
    _more = @{ @"FINGER": @"{480, 260}" };
    [self start:1 fresh:YES];
    XCTAssertTrue([[self control:@"magnifier"] waitForExistenceWithTimeout:8]);
    [self picture:@"21 magnifier"];
    [_app terminate];
    _more = @{ @"FINGER": @"{520, 40}" };
    [self start:1 fresh:YES flags:8];
    [[self control:@"magnifier"] waitForExistenceWithTimeout:8];
    [self picture:@"22 magnifier near the edge, out of reach"];
    [_app terminate];
    _more = nil;
    [self start:1 fresh:YES flags:4096];
    [[self at:at] pressForDuration:0.25];
    [self expect:@"clicks" is:1 why:@"a weapon hits at once"];
    XCTAssertFalse([self control:@"magnifier"].exists);
}

// In the inventory (state 2, flag 1): a tap clicks where it was, also when it rolls a little; one that slides
// clicks where it leaves; one that rests is a right click where it rests.
- (void)test8Bag {
    [self start:2 fresh:YES flags:1];
    CGPoint at = CGPointMake(150, 100);
    [[self at:at] tap];
    [self expect:@"clicks" is:1 why:@"a tap"];
    XCTAssertEqualWithAccuracy([self value:@"clickX"], at.x, 2);
    XCTAssertEqualWithAccuracy([self value:@"clickY"], at.y, 2);
    [self expect:@"mouse" is:0 why:@"only for a moment"];
    [[self at:at] tap];
    [self expect:@"clicks" is:2 why:@"the same place again"];
    XCTAssertEqualWithAccuracy([self value:@"clickX"], at.x, 2);
    [self drag:at by:CGVectorMake(58, 29)];
    [self expect:@"clicks" is:3 why:@"slid two slots further, once where it left"];
    XCTAssertEqualWithAccuracy([self value:@"clickX"], 208, 4);
    XCTAssertEqualWithAccuracy([self value:@"clickY"], 129, 4);
    [self expect:@"rights" is:0 why:@"sliding is no right click"];
    [[self at:CGPointMake(240, 130)] pressForDuration:1.0];
    [self expect:@"rights" is:1 why:@"rested"];
    XCTAssertEqualWithAccuracy([self value:@"clickX"], 240, 2);
    [self expect:@"clicks" is:3 why:@"and nothing else"];
    [self expect:@"mouse" is:0 why:@"let go"];
    [_app terminate];
    _more = @{ @"FINGER": @"{150, 100}" };
    [self start:2 fresh:YES flags:1];
    XCTAssertTrue([[self control:@"magnifier"] waitForExistenceWithTimeout:8]);
    [self picture:@"26 magnifier in the bag"];
    [_app terminate];
    _more = @{ @"OUTSIDE": @"1" };                 // beside the slots, a block on the pointer
    [self start:2 fresh:YES flags:1];
    [[self at:CGPointMake(600, 250)] pressForDuration:1.0];
    [self expect:@"clicks" is:1 why:@"places as long as it rests"];
    [self expect:@"rights" is:0 why:@"throws nothing"];
    [self expect:@"mouse" is:0 why:@"let go"];
    [[self at:CGPointMake(600, 250)] tap];
    [self expect:@"clicks" is:2 why:@"a tap places one"];
    _more = nil;
}

// A controller that is plugged in while playing: drifts a little, then A, right, RT, X.
- (void)test7Controller {
    _more = @{ @"CONTROLLER": @"1" };
    [self start:1 fresh:YES];
    XCTAssertTrue([self control:@"jump"].exists);
    [NSThread sleepForTimeInterval:10];
    NSString *all = [NSString stringWithContentsOfFile:[[self folder] stringByAppendingString:@"/touches.txt"] encoding:NSUTF8StringEncoding error:nil];
    NSRange start = [all rangeOfString:@"started" options:NSBackwardsSearch];
    NSString *notes = start.length ? [all substringFromIndex:start.location] : @"";
    NSUInteger last = 0;
    for (NSString *line in @[@"controller 0", @"controller 1", @"pad axis 4 to 100", @"controller 3", @"pad axis 0 to", @"pad axis 5 to 100"]) {
        NSRange r = [notes rangeOfString:line];
        XCTAssertNotEqual(r.location, NSNotFound, @"%@ in %@", line, notes);
        if (r.length) { if (![line isEqualToString:@"controller 3"]) XCTAssertGreaterThanOrEqual(r.location, last, @"%@ in %@", line, notes); last = MIN(r.location, last ?: r.location); }
    }
    XCTAssertNotEqual([notes rangeOfString:@"pad axis 2 to"].location, NSNotFound, @"attacks the way he walks");
    XCTAssertEqual([notes rangeOfString:@"pad button 2"].location, NSNotFound, @"X heals, it isn't the game's X");
    [self expect:@"actions" is:1 why:@"X heals"];
    [self expect:@"controller" is:3 why:@"in use"];
    XCTAssertFalse([self control:@"jump"].exists);
    [self picture:@"23 a controller in use"];
    [[self at:CGPointMake(480, 200)] tap];
    [NSThread sleepForTimeInterval:0.5];
    XCTAssertTrue([self control:@"jump"].exists, @"a touch brings the buttons back");
    [self expect:@"controller" is:1 why:@"at rest"];
    [_app terminate];
    [self start:0 fresh:YES];
    [NSThread sleepForTimeInterval:3];
    [[self at:[self middle:@"edit"]] tap];
    [self press:@"Controller"];
    [self picture:@"24 the controller's page"];
    [self press:@"Terraria's own layout"];
    [self picture:@"25 the game's own layout"];
    _more = nil;
}

- (void)test3Reset {
    [self start:2 fresh:NO];                      // while playing, next to the open bag's button
    [[self at:[self middle:@"edit"]] tap];
    [self press:@"Reset all"];
    [self picture:@"14 reset, asked"];
    [self press:@"Reset all"];
    [self picture:@"15 reset"];
    [self expect:@"colour" is:0x3F5297 why:@"blue again"];
    [self press:@"Done"];
    [[self at:[self middle:@"bag"]] tap];
    [self expect:@"state" is:1 why:@""];
    XCTAssertTrue([self control:@"mana"].exists);
    [self picture:@"16 playing after the reset"];
}
@end
