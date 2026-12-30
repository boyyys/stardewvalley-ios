// A finger on the touch controls and on the menu that changes them, in a simulated iPhone.
// Pictures go to the folder in PICTURES.
#import <XCTest/XCTest.h>

@interface Finger : XCTestCase
@end

@implementation Finger {
    XCUIApplication *_app;
}
- (NSString *)folder {
    NSString *folder = NSProcessInfo.processInfo.environment[@"PICTURES"] ?: @"/tmp/controls-pictures";
    [NSFileManager.defaultManager createDirectoryAtPath:folder withIntermediateDirectories:YES attributes:nil error:nil];
    return folder;
}
- (void)start:(int)state fresh:(BOOL)fresh {
    self.continueAfterFailure = YES;
    XCUIDevice.sharedDevice.orientation = UIDeviceOrientationLandscapeLeft;
    _app = [[XCUIApplication alloc] init];
    NSMutableDictionary *env = [@{ @"STATE": @(state).stringValue, @"NOTES": [[self folder] stringByAppendingString:@"/touches.txt"] } mutableCopy];
    if (fresh) env[@"FRESH"] = @"1";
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

    [[self at:[self middle:@"mana"]] tap];
    [self press:@"Hide"];
    [self picture:@"09 mana hidden"];
    [[self at:[self middle:@"aim"]] tap];
    [self picture:@"10 a stick"];
    [self press:@"Invisible joysticks"];
    [self press:@"All controls"];
    [self picture:@"11 joysticks invisible"];
    CGPoint panel = [self middle:@"panel"], bag = [self middle:@"bag"];     // it covers the bag's button now
    XCTAssertTrue(CGRectContainsPoint([self control:@"panel"].frame, bag));
    [self drag:CGPointMake(panel.x, panel.y - 65) by:CGVectorMake(0, 170)];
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

- (void)test3Reset {
    [self start:2 fresh:NO];                      // while playing, next to the open bag's button
    [[self at:[self middle:@"edit"]] tap];
    [self press:@"Reset all"];
    [self picture:@"14 reset, asked"];
    [self press:@"Reset all"];
    [self picture:@"15 reset"];
    [self press:@"Done"];
    [[self at:[self middle:@"bag"]] tap];
    [self expect:@"state" is:1 why:@""];
    XCTAssertTrue([self control:@"mana"].exists);
    [self picture:@"16 playing after the reset"];
}
@end
