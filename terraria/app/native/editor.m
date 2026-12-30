// The menu to change the touch controls, like the Stardew app's: drag to move, tap one to change its
// size, colour and how see-through it is or to take it away, or change all of them at once; and how the
// joysticks feel. It opens from the game's menus and while the inventory is open, and is over everything
// while it is.
#import "controls.h"

#define GOLD 0xFFD84D
#define DARK 0x14183A
enum { LOOK, COLOUR, STICKS, CONTROLLER, PAGES };
static const unsigned colours[] = { BLUE, 0x2B8A94, 0x3C8A46, 0xC9962B, 0xC8642A, 0xB8323E, 0xC65A94, 0x7A4BB0, 0x7A5232, 0x6B7080, 0x22242E, 0xD8DCE8 };
#define COLOURS (sizeof colours / sizeof *colours)
#define STEP 10.0                  // points the grid moves in; every second line is drawn

// Can be dragged out of the way. Keeps its touches: a view that doesn't handle them passes them on, in
// the end to the game.
@interface Panel : UIView
@property (nonatomic) BOOL put;          // where the player wants it
@end
@implementation Panel
- (void)touchesBegan:(NSSet *)t withEvent:(UIEvent *)e {}
- (void)touchesMoved:(NSSet *)t withEvent:(UIEvent *)e {
    CGPoint from = [t.anyObject previousLocationInView:self.superview], to = [t.anyObject locationInView:self.superview];
    CGSize all = self.superview.bounds.size;
    self.center = CGPointMake(MAX(0, MIN(all.width, self.center.x + to.x - from.x)), MAX(0, MIN(all.height, self.center.y + to.y - from.y)));
    self.put = YES;
}
- (void)touchesEnded:(NSSet *)t withEvent:(UIEvent *)e {}
- (void)touchesCancelled:(NSSet *)t withEvent:(UIEvent *)e {}
@end

// The ring round a control, and its name.
@interface Mark : UIView
- (void)around:(PadControl *)c chosen:(BOOL)chosen note:(NSString *)note;
@end
@implementation Mark {
    CAShapeLayer *_ring;
    UILabel *_name;
}
- (instancetype)initWithFrame:(CGRect)frame {
    self = [super initWithFrame:frame];
    self.userInteractionEnabled = NO;
    _ring = [CAShapeLayer layer];
    _ring.fillColor = nil;
    _ring.actions = @{ @"path": NSNull.null, @"strokeColor": NSNull.null, @"lineWidth": NSNull.null };
    [self.layer addSublayer:_ring];
    _name = [[UILabel alloc] init];
    _name.font = [UIFont systemFontOfSize:10 weight:UIFontWeightHeavy];
    _name.textAlignment = NSTextAlignmentCenter;
    _name.layer.shadowOpacity = 1;
    _name.layer.shadowRadius = 1.5;
    _name.layer.shadowOffset = CGSizeZero;
    [self addSubview:_name];
    return self;
}
- (void)around:(PadControl *)c chosen:(BOOL)chosen note:(NSString *)note {
    CGFloat r = c.frame.size.width / 2 + 2;
    self.center = c.center;
    _ring.path = [UIBezierPath bezierPathWithArcCenter:CGPointZero radius:r startAngle:0 endAngle:2 * M_PI clockwise:YES].CGPath;
    _ring.strokeColor = chosen ? rgb(GOLD, 1).CGColor : [UIColor colorWithWhite:1 alpha:0.45].CGColor;
    _ring.lineWidth = chosen ? 2.5 : 1;
    _ring.lineDashPattern = chosen ? nil : @[@5, @3];
    _name.text = note.length ? [NSString stringWithFormat:@"%@ (%@)", c.name, note] : c.name;
    _name.textColor = chosen ? rgb(GOLD, 1) : UIColor.whiteColor;
    [_name sizeToFit];
    // On the lower rim, inside the screen.
    CGFloat low = r - 1, room = self.superview.bounds.size.height - c.center.y - 8;
    _name.center = CGPointMake(0, MIN(low, room));
}
@end

@implementation ControlsEditor {
    __weak ControlsView *_controls;
    NSMutableDictionary<NSString *, Mark *> *_marks;
    CAShapeLayer *_lines, *_zones;
    Panel *_panel;
    UILabel *_title, *_about, *_sizeText, *_seeText, *_hueText, *_deadText, *_jumpText, *_layout;
    UISlider *_size, *_see, *_hue, *_dead, *_jumpAt;
    CAGradientLayer *_rainbow;
    NSArray<UIButton *> *_pages, *_swatches;
    UIButton *_done, *_sticks, *_grid, *_map, *_reset, *_away, *_back, *_everything, *_usable, *_always, *_same, *_jumps, *_magnifier, *_jumpsWithA, *_gamesOwn;
    int _page;
    PadControl *_chosen;
    UITouch *_finger;
    CGPoint _grip, _from;
    BOOL _dragging, _sure;
}

- (UILabel *)label:(CGFloat)size {
    UILabel *l = [[UILabel alloc] init];
    l.font = [UIFont systemFontOfSize:size weight:UIFontWeightBold];
    l.textColor = UIColor.whiteColor;
    [_panel addSubview:l];
    return l;
}
- (UIButton *)button:(NSString *)title does:(SEL)does {
    UIButton *b = [UIButton buttonWithType:UIButtonTypeCustom];
    b.titleLabel.font = [UIFont systemFontOfSize:13 weight:UIFontWeightBold];
    b.titleLabel.adjustsFontSizeToFitWidth = YES;
    b.contentEdgeInsets = UIEdgeInsetsMake(0, 7, 0, 7);
    b.layer.cornerRadius = 7;
    b.layer.borderWidth = 1.5;
    b.layer.borderColor = rgb(DARK, 1).CGColor;
    b.accessibilityIdentifier = title;
    [b setTitle:title forState:UIControlStateNormal];
    [b addTarget:self action:does forControlEvents:UIControlEventTouchUpInside];
    [_panel addSubview:b];
    [self paint:b on:NO];
    return b;
}
- (void)paint:(UIButton *)b on:(BOOL)on {
    b.backgroundColor = on ? rgb(GOLD, 1) : rgb(0x26336B, 1);
    [b setTitleColor:on ? rgb(DARK, 1) : UIColor.whiteColor forState:UIControlStateNormal];
}
- (UISlider *)slider:(float)low to:(float)high does:(SEL)does name:(NSString *)name {
    UISlider *s = [[UISlider alloc] init];
    s.minimumValue = low;
    s.maximumValue = high;
    s.minimumTrackTintColor = rgb(GOLD, 1);
    s.maximumTrackTintColor = rgb(DARK, 0.8);
    s.accessibilityIdentifier = name;
    [s addTarget:self action:does forControlEvents:UIControlEventValueChanged];
    [s addTarget:self action:@selector(keep) forControlEvents:UIControlEventTouchUpInside | UIControlEventTouchUpOutside | UIControlEventTouchCancel];
    [_panel addSubview:s];
    return s;
}

- (instancetype)initWithControls:(ControlsView *)controls {
    self = [super initWithFrame:controls.bounds];
    self.autoresizingMask = UIViewAutoresizingFlexibleWidth | UIViewAutoresizingFlexibleHeight;
    _controls = controls;
    _marks = [NSMutableDictionary dictionary];
    _lines = [CAShapeLayer layer];
    _lines.strokeColor = [UIColor colorWithWhite:1 alpha:0.10].CGColor;
    _lines.lineWidth = 0.7;
    [self.layer addSublayer:_lines];
    _panel = [[Panel alloc] init];
    _panel.backgroundColor = rgb(0x3F5297, 0.96);
    _panel.layer.cornerRadius = 12;
    _panel.accessibilityIdentifier = @"panel";
    _panel.layer.borderWidth = 2;
    _panel.layer.borderColor = rgb(DARK, 1).CGColor;
    [self addSubview:_panel];
    _zones = [CAShapeLayer layer];
    _zones.fillColor = rgb(GOLD, 0.15).CGColor;
    _zones.strokeColor = rgb(GOLD, 1).CGColor;
    _zones.lineWidth = 2;
    _zones.actions = @{ @"path": NSNull.null };
    [self.layer insertSublayer:_zones below:_panel.layer];
    _title = [self label:17];
    _title.adjustsFontSizeToFitWidth = YES;
    _about = [self label:11.5];
    _about.textColor = rgb(0xC8D0F0, 1);
    _about.numberOfLines = 2;
    _sizeText = [self label:12.5];
    _seeText = [self label:12.5];
    _size = [self slider:0.6 to:1.6 does:@selector(sized) name:@"size"];
    _see = [self slider:0 to:0.85 does:@selector(faded) name:@"see-through"];
    _hueText = [self label:12.5];
    _hueText.text = @"Any color";
    _rainbow = [CAGradientLayer layer];
    NSMutableArray *all = [NSMutableArray array];
    for (int i = 0; i <= 12; i++)
        [all addObject:(id)[UIColor colorWithHue:i / 12.0 saturation:0.6 brightness:0.75 alpha:1].CGColor];
    _rainbow.colors = all;
    _rainbow.startPoint = CGPointMake(0, 0.5);
    _rainbow.endPoint = CGPointMake(1, 0.5);
    _rainbow.cornerRadius = 4;
    _rainbow.actions = @{ @"position": NSNull.null, @"bounds": NSNull.null, @"hidden": NSNull.null };
    [_panel.layer addSublayer:_rainbow];
    _hue = [self slider:0 to:1 does:@selector(hued) name:@"any color"];
    _hue.minimumTrackTintColor = _hue.maximumTrackTintColor = UIColor.clearColor;
    NSMutableArray *swatches = [NSMutableArray array];
    for (NSUInteger i = 0; i < COLOURS; i++) {
        UIButton *b = [self button:@"" does:@selector(coloured:)];
        b.tag = i;
        b.backgroundColor = rgb(colours[i], 1);
        b.accessibilityIdentifier = [NSString stringWithFormat:@"color %d", (int)i];
        [swatches addObject:b];
    }
    _swatches = swatches;
    _deadText = [self label:12.5];
    _jumpText = [self label:12.5];
    _dead = [self slider:0.05 to:0.6 does:@selector(deadened) name:@"dead zone"];
    _jumpAt = [self slider:0.2 to:0.95 does:@selector(jumpMoved) name:@"jump at"];
    _pages = @[[self button:@"Look" does:@selector(turned:)], [self button:@"Color" does:@selector(turned:)], [self button:@"Joysticks" does:@selector(turned:)], [self button:@"Controller" does:@selector(turned:)]];
    for (UIButton *b in _pages) {
        b.titleLabel.font = [UIFont systemFontOfSize:12 weight:UIFontWeightBold];
        b.contentEdgeInsets = UIEdgeInsetsMake(0, 3, 0, 3);
    }
    for (int i = 0; i < PAGES; i++) _pages[i].tag = i;
    _usable = [self button:@"Hide unusable" does:@selector(usable)];
    _always = [self button:@"Always show" does:@selector(always)];
    _same = [self button:@"Same as the others" does:@selector(same)];
    _jumps = [self button:@"Push up to jump" does:@selector(jumps)];
    _magnifier = [self button:@"Magnifier" does:@selector(magnify)];
    _jumpsWithA = [self button:@"A jumps" does:@selector(layout:)];
    _gamesOwn = [self button:@"Terraria's own layout" does:@selector(layout:)];
    _gamesOwn.tag = 1;
    _layout = [self label:12];
    _layout.numberOfLines = 4;
    _done = [self button:@"Done" does:@selector(done)];
    _done.backgroundColor = rgb(0x2F9142, 1);
    _sticks = [self button:@"Invisible joysticks" does:@selector(sticks)];
    _grid = [self button:@"Snap to grid" does:@selector(grid)];
    _map = [self button:@"Map buttons" does:@selector(map)];
    _reset = [self button:@"Reset all" does:@selector(resetAll)];
    _away = [self button:@"Hide" does:@selector(away)];
    _back = [self button:@"Put back" does:@selector(putBack)];
    _everything = [self button:@"All controls" does:@selector(everything)];
    return self;
}

// Everything as it is now: what the panel is about, and where it and the marks are.
- (void)layoutSubviews {
    [super layoutSubviews];
    ControlsView *controls = _controls;
    CGFloat w = self.bounds.size.width, h = self.bounds.size.height;
    UIBezierPath *lines = [UIBezierPath bezierPath];
    if (g_look.grid) {
        for (CGFloat x = fmod(w / 2, 2 * STEP); x < w; x += 2 * STEP) { [lines moveToPoint:CGPointMake(x, 0)]; [lines addLineToPoint:CGPointMake(x, h)]; }
        for (CGFloat y = fmod(h / 2, 2 * STEP); y < h; y += 2 * STEP) { [lines moveToPoint:CGPointMake(0, y)]; [lines addLineToPoint:CGPointMake(w, y)]; }
    }
    _lines.path = lines.CGPath;
    [self mark];

    PadControl *c = _chosen;
    _title.text = c ? c.name : @"All controls";
    NSString *name = controller_name();
    _about.text = _page == CONTROLLER ? [NSString stringWithFormat:@"%@ The buttons on the screen hide while you use it; touch the screen to get them back.",
            name ? [name stringByAppendingString:@" is connected."] : @"None is connected: pair one in Bluetooth, or plug it in."]
        : _page == STICKS ? @"Dead zone: how far you push before anything happens. Lower \"Jump at\" = a smaller push up jumps."
        : c ? (c.uses && !c.always && g_look.onlyUsable ? [c.about stringByAppendingString:@" Shows only when you can use it."] : c.about)
        : _page == COLOUR ? @"One color for all the buttons. Tap a button to give it its own."
        : @"Drag a control to move it. Tap one to change only that one. You can drag this panel, too.";
    _size.maximumValue = c ? 2 : 1.6;
    _size.value = c ? c.factor : g_look.size;
    _see.value = c ? c.see : g_look.see;
    _dead.value = g_look.dead;
    _jumpAt.value = g_look.jumpAt;
    unsigned colour = c.colour ? c.colour.unsignedIntValue : g_look.colour;
    CGFloat hue = 0, s, b, a;
    [rgb(colour, 1) getHue:&hue saturation:&s brightness:&b alpha:&a];
    _hue.value = hue;
    for (UIButton *swatch in _swatches) {
        BOOL on = colours[swatch.tag] == colour;
        swatch.layer.borderColor = (on ? rgb(GOLD, 1) : rgb(DARK, 1)).CGColor;
        swatch.layer.borderWidth = on ? 3 : 1.5;
    }
    [self paint:_usable on:g_look.onlyUsable];
    [self paint:_magnifier on:g_look.magnifier];
    [self paint:_jumpsWithA on:!g_look.gamesLayout];
    [self paint:_gamesOwn on:g_look.gamesLayout];
    _layout.text = g_look.gamesLayout
        ? @"LT jump   RT attack   LB RB previous, next item\nA mount   B hook, open, talk   X lock on   Y bag\nLeft stick in: circle or cross   Right stick in: pick the right tool\nMenu: map"
        : @"A jump   RT attack   LB RB previous, next item\nB or LT hook, open, talk   X heal   Y bag   Menu: map\nD-pad: up mount, down lock on, left mana, right buffs\nLeft stick in: circle or cross   Right stick in: lock on";
    [self paint:_always on:c.always];
    [self paint:_jumps on:g_look.upJumps];
    _same.enabled = !c || c.colour;
    [_same setTitle:c ? @"Same as the others" : @"Same for every button" forState:UIControlStateNormal];
    for (UIButton *page in _pages) [self paint:page on:page.tag == _page];
    [self numbers];
    [self paint:_sticks on:g_look.noSticks];
    [self paint:_grid on:g_look.grid];
    [self paint:_map on:controls.editsMap];
    [_reset setTitle:_sure ? @"Sure? Tap again" : @"Reset all" forState:UIControlStateNormal];
    [_away setTitle:c.off ? @"Show" : @"Hide" forState:UIControlStateNormal];
    [self paint:_away on:c.off];
    _back.enabled = c.moved || c.factor != 1 || c.see != 0 || c.off || c.colour || c.always;
    _back.alpha = _back.enabled ? 1 : 0.5;

    NSMutableArray<UIButton *> *row = [NSMutableArray array];
    if (_page == COLOUR) [row addObject:_same];
    else if (_page == STICKS) [row addObjectsFromArray:@[_jumps, _sticks]];
    else if (_page == CONTROLLER) [row addObjectsFromArray:@[_jumpsWithA, _gamesOwn]];
    else if (!c) [row addObjectsFromArray:@[_usable, _magnifier, _grid, _map, _reset]];
    else {
        if (!c.isStick && !c.isNeeded) [row addObject:_away];
        if (c.uses) [row addObject:_always];
        [row addObject:_back];
    }
    if (c) [row addObject:_everything];
    for (UIButton *b in @[_sticks, _grid, _map, _reset, _away, _back, _everything, _usable, _always, _same, _jumps, _magnifier, _jumpsWithA, _gamesOwn])
        b.hidden = ![row containsObject:b];
    _size.hidden = _see.hidden = _sizeText.hidden = _seeText.hidden = _page != LOOK;
    _hue.hidden = _hueText.hidden = _rainbow.hidden = _page != COLOUR;
    for (UIButton *b in _swatches) b.hidden = _page != COLOUR;
    _dead.hidden = _deadText.hidden = _page != STICKS;
    _jumpAt.hidden = _jumpText.hidden = _page != STICKS || !g_look.upJumps;
    _layout.hidden = _page != CONTROLLER;
    _pages[STICKS].hidden = c && !c.isStick;
    _pages[CONTROLLER].hidden = c != nil;
    CGFloat pw = MIN(500, w - 24), in = 14, each = (pw - 2 * in - 8 * (row.count - 1)) / row.count;
    CGFloat top = 78, second = 109, bottom = 144, tab = (pw - 2 * in - 106 - 72) / PAGES - 5;
    _title.frame = CGRectMake(in, 10, 104, 30);
    for (int i = 0; i < PAGES; i++) _pages[i].frame = CGRectMake(in + 106 + i * (tab + 5), 10, tab, 30);
    _done.frame = CGRectMake(pw - in - 70, 10, 70, 30);
    _layout.frame = CGRectMake(in, top - 3, pw - 2 * in, 66);
    _about.frame = CGRectMake(in, 43, pw - 2 * in, 32);
    for (UILabel *text in @[_sizeText, _deadText]) text.frame = CGRectMake(in, top, 132, 30);
    for (UILabel *text in @[_seeText, _jumpText, _hueText]) text.frame = CGRectMake(in, second, 132, 30);
    for (UISlider *slider in @[_size, _dead]) slider.frame = CGRectMake(in + 136, top, pw - 2 * in - 136, 30);
    for (UISlider *slider in @[_see, _jumpAt, _hue]) slider.frame = CGRectMake(in + 136, second, pw - 2 * in - 136, 30);
    _rainbow.frame = CGRectMake(in + 138, second + 11, pw - 2 * in - 140, 8);
    CGFloat every = (pw - 2 * in + 6) / COLOURS;
    for (NSUInteger i = 0; i < COLOURS; i++) _swatches[i].frame = CGRectMake(in + i * every, top - 1, every - 6, 30);
    for (NSUInteger i = 0; i < row.count; i++)
        row[i].frame = CGRectMake(in + i * (each + 8), bottom, each, 33);
    CGSize size = CGSizeMake(pw, 186);
    // Where it covers the least, above all not the one it is about.
    CGFloat best = INFINITY;
    CGRect frame = CGRectZero;
    for (NSNumber *y in @[@(h * 0.434 - size.height / 2), @8, @(h - size.height - 12)]) {
        CGRect at = CGRectMake((w - size.width) / 2, y.doubleValue, size.width, size.height);
        CGFloat covers = 0;
        for (PadControl *other in controls.shown) {
            CGRect both = CGRectIntersection(at, other.frame);
            if (!CGRectIsNull(both)) covers += both.size.width * both.size.height * (other == c ? 50 : 1);
        }
        if (covers < best) { best = covers; frame = at; }
    }
    CGRect now = CGRectMake(_panel.frame.origin.x, _panel.frame.origin.y, size.width, size.height);
    if (_panel.put && c && !CGRectIsNull(CGRectIntersection(now, c.frame)))
        _panel.put = NO;
    _panel.frame = _panel.put ? now : frame;
}
- (void)mark {
    NSMutableSet *gone = [NSMutableSet setWithArray:_marks.allKeys];
    for (PadControl *c in _controls.shown) {
        Mark *m = _marks[c.key];
        if (!m) {
            _marks[c.key] = m = [[Mark alloc] initWithFrame:CGRectZero];
            [self insertSubview:m belowSubview:_panel];
        }
        m.hidden = NO;
        [gone removeObject:c.key];
        [m around:c chosen:c == _chosen note:c.off ? @"hidden" : c.isStick && g_look.noSticks ? @"invisible" : nil];
    }
    for (NSString *key in gone)
        _marks[key].hidden = YES;
    // On the sticks: the dead zone as a circle, and the line from which up is a jump.
    UIBezierPath *zones = [UIBezierPath bezierPath];
    for (PadControl *c in _page == STICKS ? _controls.shown : @[]) {
        if (!c.isStick) continue;
        CGFloat full = c.frame.size.width / 2 * 0.75, x = c.center.x, y = c.center.y;
        [zones moveToPoint:CGPointMake(x + full * g_look.dead, y)];
        [zones addArcWithCenter:c.center radius:full * g_look.dead startAngle:0 endAngle:2 * M_PI clockwise:YES];
        if (![c.key isEqualToString:@"move"] || !g_look.upJumps) continue;
        CGFloat up = asin(g_look.jumpAt);
        [zones moveToPoint:CGPointMake(x - full * cos(up), y - full * g_look.jumpAt)];
        [zones addArcWithCenter:c.center radius:full startAngle:M_PI + up endAngle:2 * M_PI - up clockwise:YES];
        [zones closePath];
    }
    _zones.path = zones.CGPath;
}
- (void)numbers {
    _sizeText.text = [NSString stringWithFormat:@"Size: %.0f%%", (_chosen ? _chosen.factor : g_look.size) * 100];
    _seeText.text = [NSString stringWithFormat:@"See-through: %.0f%%", (_chosen ? _chosen.see : g_look.see) * 100];
    _deadText.text = [NSString stringWithFormat:@"Dead zone: %.0f%%", g_look.dead * 100];
    _jumpText.text = [NSString stringWithFormat:@"Jump at: %.0f%% up", g_look.jumpAt * 100];
}
// After a change that isn't a drag.
- (void)changed {
    [_controls refresh];
    [_controls layoutIfNeeded];
    [self setNeedsLayout];
}
- (void)keep { [_controls save]; [self setNeedsLayout]; }
- (void)choose:(PadControl *)c {
    _sure = NO;
    _chosen = c;
    if (c && (_page == CONTROLLER || (_page == STICKS && !c.isStick))) _page = LOOK;
    [self setNeedsLayout];
}

// ---- the panel ---------------------------------------------------------------------------------------
- (void)sized {
    CGFloat v = round(_size.value * 20) / 20;
    if (_chosen) _chosen.factor = v; else g_look.size = v;
    [self slid];
}
- (void)faded {
    CGFloat v = round(_see.value * 20) / 20;
    if (_chosen) _chosen.see = v; else g_look.see = v;
    [self slid];
}
// While a slider moves the panel stays where it is.
- (void)slid {
    [_controls setNeedsLayout];
    [_controls layoutIfNeeded];
    [self mark];
    [self numbers];
}
- (void)turned:(UIButton *)page { _page = (int)page.tag; _sure = NO; [self setNeedsLayout]; }
- (void)colour:(unsigned)c {
    if (_chosen) _chosen.colour = @(c); else g_look.colour = c;
}
- (void)coloured:(UIButton *)swatch { [self colour:colours[swatch.tag]]; [self changed]; [self keep]; }
- (void)hued {
    CGFloat r, g, b, a;
    [[UIColor colorWithHue:MIN(_hue.value, 0.999) saturation:0.6 brightness:0.62 alpha:1] getRed:&r green:&g blue:&b alpha:&a];
    [self colour:(unsigned)(r * 255 + 0.5) << 16 | (unsigned)(g * 255 + 0.5) << 8 | (unsigned)(b * 255 + 0.5)];
    [self slid];
}
// One: no colour of its own. All: none has.
- (void)same {
    for (PadControl *c in _chosen ? @[_chosen] : _controls.all) c.colour = nil;
    [self changed];
    [self keep];
}
- (void)deadened { g_look.dead = round(_dead.value * 100) / 100; [self slid]; }
- (void)jumpMoved { g_look.jumpAt = round(_jumpAt.value * 100) / 100; [self slid]; }
- (void)jumps { g_look.upJumps = !g_look.upJumps; [self changed]; [self keep]; }
- (void)magnify { g_look.magnifier = !g_look.magnifier; [self keep]; }
- (void)layout:(UIButton *)b { g_look.gamesLayout = b.tag; [self keep]; }
- (void)usable { g_look.onlyUsable = !g_look.onlyUsable; [self changed]; [self keep]; }
- (void)always { _chosen.always = !_chosen.always; [self changed]; [self keep]; }
- (void)done { [_controls save]; _controls.editing = NO; }
- (void)sticks { g_look.noSticks = !g_look.noSticks; [self changed]; [self keep]; }
- (void)grid { g_look.grid = !g_look.grid; [self changed]; [self keep]; }
- (void)map { _controls.editsMap = !_controls.editsMap; [self choose:nil]; }
- (void)away { _chosen.off = !_chosen.off; [self changed]; [self keep]; }
- (void)putBack {
    _chosen.moved = _chosen.off = NO;
    _chosen.factor = 1;
    _chosen.see = 0;
    _chosen.colour = nil;
    _chosen.always = NO;
    [self changed];
    [self keep];
}
- (void)everything { [self choose:nil]; }
- (void)resetAll {
    if (_sure) {
        [_controls reset];
        [_controls layoutIfNeeded];
    }
    _sure = !_sure;
    [self setNeedsLayout];
}

// ---- dragging ------------------------------------------------------------------------------------------
- (PadControl *)at:(CGPoint)p {
    PadControl *best = nil;
    CGFloat least = INFINITY;
    for (PadControl *c in _controls.shown) {
        CGFloat far = hypot(p.x - c.center.x, p.y - c.center.y), r = c.frame.size.width / 2;
        if (far < r + 8 && far / r < least) { least = far / r; best = c; }
    }
    return best;
}
- (void)touchesBegan:(NSSet *)touches withEvent:(UIEvent *)e {
    if (_finger)
        return;
    _finger = touches.anyObject;
    _from = [_finger locationInView:self];
    _dragging = NO;
    PadControl *c = [self at:_from];
    _grip = CGPointMake(c.center.x - _from.x, c.center.y - _from.y);
    if (c && c != _chosen)
        [[[UIImpactFeedbackGenerator alloc] initWithStyle:UIImpactFeedbackStyleLight] impactOccurred];
    [self choose:c];
}
- (void)touchesMoved:(NSSet *)touches withEvent:(UIEvent *)e {
    if (![touches containsObject:_finger] || !_chosen)
        return;
    CGPoint p = [_finger locationInView:self];
    if (!_dragging && hypot(p.x - _from.x, p.y - _from.y) < 5)
        return;
    _dragging = YES;
    CGFloat w = self.bounds.size.width, h = self.bounds.size.height, r = _chosen.frame.size.width / 2;
    CGFloat x = p.x + _grip.x, y = p.y + _grip.y;
    if (g_look.grid) {                           // counted from the middle, so both sides can match
        x = w / 2 + round((x - w / 2) / STEP) * STEP;
        y = h / 2 + round((y - h / 2) / STEP) * STEP;
    }
    x = MAX(r * 0.7, MIN(w - r * 0.7, x));       // never quite off the screen
    y = MAX(r * 0.7, MIN(h - r * 0.7, y));
    _chosen.moved = YES;
    _chosen.place = CGPointMake(x / w, y / h);
    _chosen.center = CGPointMake(x, y);
    _panel.alpha = 0.2;
    [self mark];
}
- (void)touchesEnded:(NSSet *)touches withEvent:(UIEvent *)e {
    if (![touches containsObject:_finger])
        return;
    _finger = nil;
    _panel.alpha = 1;
    if (_dragging)
        [self keep];
    _dragging = NO;
}
- (void)touchesCancelled:(NSSet *)touches withEvent:(UIEvent *)e { [self touchesEnded:touches withEvent:e]; }
@end
