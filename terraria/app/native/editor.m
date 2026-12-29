// The menu to change the touch controls, like the Stardew app's: drag to move, tap one to change its
// size and how see-through it is or to take it away, or change all of them at once. It opens from the
// game's menus and while the inventory is open, and is over everything while it is.
#import "controls.h"

#define GOLD 0xFFD84D
#define DARK 0x14183A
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
    CAShapeLayer *_lines;
    Panel *_panel;
    UILabel *_title, *_about, *_sizeText, *_seeText;
    UISlider *_size, *_see;
    UIButton *_done, *_sticks, *_grid, *_map, *_reset, *_away, *_back, *_everything;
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
    _title = [self label:17];
    _about = [self label:11.5];
    _about.textColor = rgb(0xC8D0F0, 1);
    _about.numberOfLines = 2;
    _sizeText = [self label:12.5];
    _seeText = [self label:12.5];
    _size = [self slider:0.6 to:1.6 does:@selector(sized) name:@"size"];
    _see = [self slider:0 to:0.85 does:@selector(faded) name:@"see-through"];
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
    _about.text = c ? c.about : @"Drag a control to move it. Tap one to change only that one. You can drag this panel, too.";
    _size.maximumValue = c ? 2 : 1.6;
    _size.value = c ? c.factor : g_look.size;
    _see.value = c ? c.see : g_look.see;
    [self numbers];
    [self paint:_sticks on:g_look.noSticks];
    [self paint:_grid on:g_look.grid];
    [self paint:_map on:controls.editsMap];
    [_reset setTitle:_sure ? @"Sure? Tap again" : @"Reset all" forState:UIControlStateNormal];
    [_away setTitle:c.off ? @"Show" : @"Hide" forState:UIControlStateNormal];
    [self paint:_away on:c.off];
    _back.enabled = c.moved || c.factor != 1 || c.see != 0 || c.off;
    _back.alpha = _back.enabled ? 1 : 0.5;

    NSMutableArray<UIButton *> *row = [NSMutableArray array];
    if (!c) [row addObjectsFromArray:@[_sticks, _grid, _map, _reset]];
    else {
        if (c.isStick) [row addObject:_sticks];
        else if (!c.isNeeded) [row addObject:_away];
        [row addObjectsFromArray:@[_back, _everything]];
    }
    for (UIButton *b in @[_sticks, _grid, _map, _reset, _away, _back, _everything])
        b.hidden = ![row containsObject:b];
    CGFloat pw = MIN(500, w - 24), in = 14, each = (pw - 2 * in - 8 * (row.count - 1)) / row.count;
    _title.frame = CGRectMake(in, 8, pw - 130, 21);
    _about.frame = CGRectMake(in, 29, pw - 130, 30);
    _done.frame = CGRectMake(pw - in - 88, 11, 88, 38);
    _sizeText.frame = CGRectMake(in, 60, 132, 30);
    _size.frame = CGRectMake(in + 136, 60, pw - 2 * in - 136, 30);
    _seeText.frame = CGRectMake(in, 91, 132, 30);
    _see.frame = CGRectMake(in + 136, 91, pw - 2 * in - 136, 30);
    for (NSUInteger i = 0; i < row.count; i++)
        row[i].frame = CGRectMake(in + i * (each + 8), 126, each, 33);
    CGSize size = CGSizeMake(pw, 168);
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
}
- (void)numbers {
    _sizeText.text = [NSString stringWithFormat:@"Size: %.0f%%", (_chosen ? _chosen.factor : g_look.size) * 100];
    _seeText.text = [NSString stringWithFormat:@"See-through: %.0f%%", (_chosen ? _chosen.see : g_look.see) * 100];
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
- (void)done { [_controls save]; _controls.editing = NO; }
- (void)sticks { g_look.noSticks = !g_look.noSticks; [self changed]; [self keep]; }
- (void)grid { g_look.grid = !g_look.grid; [self changed]; [self keep]; }
- (void)map { _controls.editsMap = !_controls.editsMap; [self choose:nil]; }
- (void)away { _chosen.off = !_chosen.off; [self changed]; [self keep]; }
- (void)putBack {
    _chosen.moved = _chosen.off = NO;
    _chosen.factor = 1;
    _chosen.see = 0;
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
