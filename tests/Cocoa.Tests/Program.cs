using Cocoa.Core;
using System.Text.Json;

var checks = new List<object>();
var area = new DesktopArea(-1920,0,1920,1040);
var world = new WorldSnapshot(new Vec(-800,700),0,1,14);
int failed=0;
void Check(string name,bool pass) { checks.Add(new{name,pass}); Console.WriteLine($"{(pass?"PASS":"FAIL")} {name}"); if(!pass)failed++; }
PetEngine Create(int seed=42,BehaviorMode mode=BehaviorMode.Autonomous) => new(new PetSettings{Mode=mode},area,seed);
void Advance(PetEngine p,double seconds,WorldSnapshot? sample=null)
{ for(double t=0;t<seconds;t+=.05)p.Tick(Math.Min(.05,seconds-t),sample??world); }

var p=Create();
p.BeginTouch(BodyZone.Head); Advance(p,3); Check("headpat continues and increases affection",p.Action==ActionKind.Pet&&p.State.Affection>.54); p.EndTouch(); Check("headpat ends in warm reaction",p.Action is ActionKind.Happy or ActionKind.Shy);
foreach (int side in new[]{-1,1})
{
    p=Create();
    var start=p.Position;
    var held=world with{Cursor=start+new Vec(side*40,-p.CharacterHeight*.35),PointerHeld=true};
    p.BeginTouch(BodyZone.Waist);
    Advance(p,4.3,held);
    Check($"long tickle from {side} starts the dedicated flee moving away",
        p.Action==ActionKind.TickleFlee && !p.IsTouching && p.State.Annoyance>.1 &&
        p.Facing==-side && (p.Position.X-start.X)*side<0);
    var runningAt=p.Position;
    p.EndTouch();
    Advance(p,.25,held with{PointerHeld=false});
    Check($"flee from {side} continues after the button is released",
        p.Action==ActionKind.TickleFlee && (p.Position.X-runningAt.X)*side<0);
    for (int i=0;i<75 && p.Action==ActionKind.TickleFlee;i++)
        p.Tick(.04,held with{PointerHeld=false});
    var standing=p.Position;
    Check($"flee from {side} ends directly in the existing panting action",
        p.Action==ActionKind.CatchBreath && !p.IsDizzy && p.Facing==-side && p.Duration==2.35);
    Advance(p,1.5);
    Check($"panting after flee from {side} stays at the stop position",
        p.Action==ActionKind.CatchBreath && p.Position==standing);
    Advance(p,1);
    Check($"panting after flee from {side} ends in idle",p.Action==ActionKind.Idle && p.Position==standing);
}
p=Create();
p.BeginTouch(BodyZone.Waist);
Advance(p,6.9,world with{PointerHeld=true});
Check("finishing a tickle escape can pant while the old press is still held",
    p.Action==ActionKind.CatchBreath && !p.IsTouching);
p=Create();p.State.Annoyance=.7;
for (int i=0;i<20 && p.Action!=ActionKind.Evade;i++) p.Decide();
Check("ordinary avoidance uses its original action",p.Action==ActionKind.Evade);
p=Create();
p.SetPosition(new Vec(area.Left+p.CharacterHeight*.3,p.Position.Y));
var edgeStart=p.Position;
var edgeCursor=world with{Cursor=edgeStart+new Vec(40,-p.CharacterHeight*.35)};
p.Tick(.02,edgeCursor);
p.Force(ActionKind.TickleFlee);
Advance(p,.4,edgeCursor);
Check("flee at the edge turns into the available desktop space",
    p.Action==ActionKind.TickleFlee && p.Facing==1 && p.Position.X>edgeStart.X+25);
p=Create();p.Settings.Tickling=false;p.BeginTouch(BodyZone.Waist);Check("tickle toggle works",p.Action==ActionKind.Idle&&!p.IsTouching);
foreach (int facing in new[]{-1,1})
{
    p=Create();
    var route=world with{Cursor=p.Position+new Vec(facing*400,-100)};
    p.Tick(.05,route);
    p.Force(ActionKind.Seek);
    Advance(p,.2,route);
    p.BeginTouch(BodyZone.Feet);
    Check($"moving foot touch stumbles toward {facing}",p.Action==ActionKind.Stumble && p.Facing==facing);
    Advance(p,.8,route);
    Check($"stumble falls in the same direction {facing}",p.Action==ActionKind.Fall && p.Facing==facing);
    Advance(p,1.55,route);
    Check($"fallen reaction keeps direction {facing}",p.IsFallen && p.Facing==facing &&
        p.Action is ActionKind.Sad or ActionKind.Angry);
    Advance(p,2,route);
    Check($"recovery keeps direction {facing}",p.Action==ActionKind.Recover && p.Facing==facing);
    Advance(p,1.7,route);
    Check($"stumble toward {facing} finishes with the brush-off",p.Action==ActionKind.BrushOff);
}
p=Create();p.Settings.Tripping=false;p.Force(ActionKind.Run);p.BeginTouch(BodyZone.Feet);Check("tripping toggle works",p.Action!=ActionKind.Stumble);

p = Create();
p.BeginTouch(BodyZone.Waist);
p.EndTouch();
Advance(p, .3);
Check("a short waist click leaves the laugh visible", p.Action == ActionKind.Tickle && !p.IsTouching);
Advance(p, .4);
Check("short tickle opens a moment to catch her breath", p.Action == ActionKind.TickleRecover && !p.IsGuardingWaist);
p.BeginTouch(BodyZone.Waist);
Check("uncovered waist can be tickled again", p.Action == ActionKind.Tickle && p.IsTouching && p.ReactionVariant == 1);
p.EndTouch();
Advance(p, 1.2);
Check("a second tickle leads to the protective pose", p.IsGuardingWaist && !p.IsTouching);
double guardedAnnoyance = p.State.Annoyance;
p.BeginTouch(BodyZone.Waist);
Check("crossed arms block another tickle without increasing annoyance",
    p.IsGuardingWaist && !p.IsTouching && p.State.Annoyance == guardedAnnoyance);
Advance(p, 3.8);
Check("waist becomes available again after the protective pose", !p.IsGuardingWaist);

p = Create();
p.BeginTouch(BodyZone.Waist);
Advance(p, 1.35);
p.EndTouch();
Check("medium hold starts to protect her waist", p.Action == ActionKind.GuardWaist && !p.IsGuardingWaist);
p.BeginTouch(BodyZone.Waist);
Check("a touch before her arms cross gets through", p.IsTouching && p.Action == ActionKind.Tickle && p.ReactionVariant == 1);

p = Create();
p.State.Affection = .9;
p.BeginTouch(BodyZone.Waist);
Advance(p, 4.3);
Check("a friendly long tickle can end by guarding instead of running", p.IsGuardingWaist && !p.IsTouching);

p = Create();
p.Force(ActionKind.Walk);
var feetPointer = p.Position - new Vec(0, p.CharacterHeight * .23);
p.Tick(.04, world with { Cursor = feetPointer - new Vec(400,0) });
p.Tick(.05, world with { Cursor = feetPointer, CursorSpeed = 2500 });
Check("quick movement toward the feet does not replace the trippable walk", p.CanTrip);
p.BeginTouch(BodyZone.Feet);
Check("foot click after fast approach starts stumbling", p.Action == ActionKind.Stumble);

foreach (int side in new[] { -1, 1 })
{
    p = Create();
    Vec start = p.Position;
    var closePointer = start + new Vec(side * 45, -p.CharacterHeight * .54);
    p.Tick(.04, world with { Cursor = closePointer + new Vec(side * 400,0) });
    p.Tick(.04, world with { Cursor = closePointer, CursorSpeed = 2100 });
    Advance(p, .55);
    Check($"fast approach from {side} immediately retreats away from the approach", p.Action == ActionKind.Backstep &&
        p.Facing == side && (p.Position.X - start.X) * side < -15);
    Advance(p, .6);
    var surprisedX = p.Position.X;
    Advance(p, .3);
    Check($"startle from {side} holds the surprised pose after the retreat", p.Action == ActionKind.Surprised &&
        p.Position.X == surprisedX);
}

foreach (var zone in new[] { BodyZone.Head, BodyZone.Waist })
{
    p = Create();
    var start = p.Position;
    var close = start - new Vec(18,p.CharacterHeight * .55);
    var away = close - new Vec(425,0);
    p.Tick(.05, world with { Cursor = away });
    p.Tick(.05, world with { Cursor = close, CursorSpeed = 3200, DpiScale = 1.5, PointerHeld = true });
    Check($"{zone} press shields the time before the touch animation begins", p.Action == ActionKind.Idle);
    p.BeginTouch(zone);
    p.Tick(.05, world with { Cursor = away, CursorSpeed = 3200, DpiScale = 1.5, PointerHeld = true });
    p.Tick(.05, world with { Cursor = close, CursorSpeed = 3200, DpiScale = 1.5, PointerHeld = true });
    Check($"{zone} touch continues through a fast pointer move",
        p.IsTouching && p.Action == (zone == BodyZone.Head ? ActionKind.Pet : ActionKind.Tickle));
    p.EndTouch();
    p.Tick(.05, world with { Cursor = away });
    p.Tick(.05, world with { Cursor = close, CursorSpeed = 3200, DpiScale = 1.5 });
    Check($"{zone} release keeps its reaction through an immediate fast return",
        p.Position == start && p.Action is not (ActionKind.Backstep or ActionKind.Surprised));
    Advance(p,3.2);
    p.Force(ActionKind.Idle);
    p.Tick(.05, world with { Cursor = away });
    p.Tick(.05, world with { Cursor = close, CursorSpeed = 3200, DpiScale = 1.5 });
    Check($"{zone} reaction allows a later fresh outside approach to startle", p.Action == ActionKind.Backstep);
}

p = Create();
var middle = p.Position - new Vec(0,p.CharacterHeight * .55);
p.Tick(.05, world with { Cursor = middle - new Vec(400,0) });
p.Tick(.05, world with { Cursor = middle - new Vec(130,0) });
p.Tick(.05, world with { Cursor = middle, CursorSpeed = 3300 });
Check("quick movement entirely inside the near range does not startle", p.Action == ActionKind.Idle);
p.Tick(.05, world with { Cursor = middle + new Vec(-180,-105) });
p.Tick(.05, world with { Cursor = middle + new Vec(80,-105), CursorSpeed = 3200 });
Check("a tangential pass with little inward motion does not startle", p.Action == ActionKind.Idle);
p.Tick(.05, world with { Cursor = middle - new Vec(400,0) });
p.Tick(.05, world with { Cursor = middle, CursorSpeed = 2000, DpiScale = 1.5 });
Check("startle speed is measured in logical units at high DPI", p.Action == ActionKind.Idle);

p = Create();
Vec cursor = new(-1000, 500);
p.BeginDrag(cursor);
for (int i = 1; i <= 6; i++)
    p.Tick(.06, world with { Cursor = cursor + new Vec(i * 70, 0) });
Check("fast straight drag stays steady", !p.IsDizzy);
p.BeginDrag(cursor);
for (int i = 1; i <= 12; i++)
    p.Tick(.02, world with { Cursor = cursor + new Vec(i % 2 == 0 ? -5 : 5, 0) });
Check("small mouse jitter does not cause dizziness", !p.IsDizzy);
p.BeginDrag(cursor);
for (int i = 1; i <= 8; i++)
    p.Tick(.07, world with { Cursor = cursor + new Vec(i % 2 == 0 ? -126 : 126, 0), DpiScale = 1.75 });
Check("rapid drag reversals trigger a dizzy reaction across DPI scales", p.IsDizzy && p.Action == ActionKind.Dragged);
p.EndDrag();
var dizzyAnchor = p.Position;
Check("dizzy drop starts the dedicated staggering action", p.Action == ActionKind.Dizzy && p.IsDizzy && p.Duration >= 2.45);
Advance(p, .33);
double leanRight = p.Position.X;
Advance(p, .59);
Check("dizzy feet stay at the landing height as balance shifts across the landing point",
    leanRight > dizzyAnchor.X && p.Position.X < dizzyAnchor.X && p.Position.Y == dizzyAnchor.Y);
Advance(p, 2.5);
Check("stagger flows into stationary panting at the landing position",
    p.Action == ActionKind.CatchBreath && !p.IsDizzy && p.Position == dizzyAnchor);
p.BeginTouch(BodyZone.Head);
Advance(p, .75);
Check("panting stays in place through its recovery", p.Action == ActionKind.CatchBreath &&
    p.Position == dizzyAnchor && !p.IsTouching);
Advance(p, 1.6);
Check("panting finishes in idle at the same spot", p.Action == ActionKind.Idle && p.Position == dizzyAnchor);

p = Create();
var floor = p.Position;
p.Force(ActionKind.ClimbDown);
Check("climbing down is skipped at the floor", !p.IsClimbing);
p.Force(ActionKind.ClimbUp);
double upperTarget = p.ClimbTargetY;
Advance(p, p.Duration * .5);
Check("climbing up moves vertically through intermediate positions",
    p.Action == ActionKind.ClimbUp && p.Position.X == floor.X && p.Position.Y < floor.Y && p.Position.Y > upperTarget);
Check("the ascent travels whole rungs and advances the gait by the traveled distance",
    Math.Abs((floor.Y - upperTarget) / p.ClimbRungSpacing - Math.Round((floor.Y - upperTarget) / p.ClimbRungSpacing)) < 1e-9 &&
    Math.Abs(p.ClimbCycle * 2 * p.ClimbRungSpacing - (floor.Y - p.Position.Y)) < 1e-9);
Advance(p, p.Duration * .5 + .01);
Check("climbing stops at the higher anchor", p.Action == ActionKind.Idle && p.Position.Y == upperTarget);
p.Force(ActionKind.ClimbDown);
double lowerTarget = p.ClimbTargetY;
Advance(p, p.Duration * .5);
Check("climbing down moves vertically through intermediate positions",
    p.Action == ActionKind.ClimbDown && p.Position.X == floor.X && p.Position.Y > upperTarget && p.Position.Y < lowerTarget);
Check("the descending gait advances with the same positive spatial cadence",
    Math.Abs(p.ClimbCycle * 2 * p.ClimbRungSpacing - (p.Position.Y - upperTarget)) < 1e-9);
Advance(p, p.Duration * .5 + .01);
Check("descent stays inside the work area", p.Action == ActionKind.Idle && p.Position.Y == lowerTarget && lowerTarget <= area.Bottom - 6);
p.SetPosition(new Vec(floor.X, area.Top + p.CharacterHeight * 1.1));
p.Force(ActionKind.ClimbUp);
Check("climbing up respects head room at the top", !p.IsClimbing);

p = Create(21);
var autonomousClimbs = new HashSet<ActionKind>();
p.ActionChanged += e =>
{
    if (e.Action is ActionKind.ClimbUp or ActionKind.ClimbDown) autonomousClimbs.Add(e.Action);
};
Advance(p, 1800);
Check("autonomous behavior chooses both climb directions", autonomousClimbs.Count == 2);

p = Create();
p.SetPosition(new Vec(area.Left+area.Width*.5,area.Top+area.Height*.55));
var interior = p.Position;
p.Tick(31,world with { PointerHeld = true });
p.Tick(.03,world);
Check("the middle of the display is ineligible for automatic peeking",
    !p.IsAtEdge && p.Position == interior && !p.LastScores.Any(s=>s.Action==ActionKind.EdgePeek));
foreach (var side in new[] { EdgeSide.Left, EdgeSide.Right, EdgeSide.Bottom })
{
    p = Create(42+(int)side);
    p.Tick(31,world with { PointerHeld = true });
    p.SetPosition(side switch
    {
        EdgeSide.Left => new Vec(area.Left+p.CharacterHeight*.38,650),
        EdgeSide.Right => new Vec(area.Right-p.CharacterHeight*.38,650),
        _ => new Vec(area.Left+area.Width*.5,area.Bottom-6)
    });
    var nearby = p.Position;
    p.Tick(.02,world);
    for(int i=0;i<120 && !p.IsAtEdge;i++) p.Decide();
    Check($"nearby {side} automatic peek starts hiding in place without docking",
        p.Action==ActionKind.EdgeHide && p.PeekSide==side && !p.IsDocked &&
        p.Position==nearby && p.Reveal==1 && p.EdgeEntryBlend==0);
    Advance(p,.45);
    Check($"nearby {side} automatic peek withdraws gradually", p.Action==ActionKind.EdgeHide && p.Reveal is >0 and <1);
    Advance(p,1.8);
    Check($"nearby {side} automatic peek emerges on the same edge", p.Action==ActionKind.EdgePeek &&
        p.PeekSide==side && !p.IsDocked && p.Reveal is >.4 and <.5);
}

foreach (var side in new[] { EdgeSide.Left, EdgeSide.Right, EdgeSide.Bottom })
{
    p = Create();
    p.BeginDrag();
    p.EndDrag(side);
    Advance(p, 20);
    p.DiscoverPeek();
    Check($"{side} drop stays in docked peek", p.IsDocked && p.PeekSide == side && p.Reveal == .55);
    var dockPosition = p.Position;
    p.GreetFromDock();
    Advance(p, .4);
    p.GreetFromDock();
    Check($"{side} waves from the same dock without restarting", p.Action == ActionKind.DockWave &&
        p.IsDocked && p.ActionTime > .35 && p.Position == dockPosition);
    Advance(p, 1.3);
    Check($"{side} greeting returns to stationary peek", p.IsDocked && p.Action == ActionKind.EdgePeek && p.Position == dockPosition);
    p.BeginTouch(BodyZone.Head);
    p.EndTouch();
    Check($"{side} click starts emerging", !p.IsDocked && p.Action == ActionKind.EdgeReturn);
    Advance(p, 1.4);
    Check($"{side} click finishes inside the screen", !p.IsAtEdge && p.Reveal == 1);
    p.BeginDrag();
    p.EndDrag(side);
    p.BeginDrag();
    p.EndDrag();
    Check($"dragging away from {side} lands normally", !p.IsDocked && p.Action == ActionKind.Land);
}
p = Create();
p.Settings.EdgePeeking = false;
p.BeginDrag();
p.EndDrag(EdgeSide.Bottom);
Check("edge preference disables drop docking", !p.IsDocked && p.Action == ActionKind.Land);
Check("edge snap retains a small release margin",
    area.FindDockEdge(new Vec(area.Left + 30, 400), 24, EdgeSide.Left) == EdgeSide.Left &&
    area.FindDockEdge(new Vec(area.Left + 40, 400), 24, EdgeSide.Left) is null);
p=Create();p.BeginDrag();p.DragTo(new Vec(-99999,99999));Advance(p,30);Check("drag never times out",p.Action==ActionKind.Dragged);p.EndDrag();Check("drop clamps back to display",p.Position.X>=area.Left&&p.Position.Y<=area.Bottom&&p.Action==ActionKind.Land);
var releasePosition = new Vec(-800, 700);
p = Create();
p.BeginDrag();
p.DragTo(releasePosition);
p.EndDrag();
Check("release keeps the suspended frame at the mouse-up position",
    p.Action == ActionKind.Land && p.AnimationAction == ActionKind.Dragged && p.Position == releasePosition);
p.Tick(.05, world);
double firstDrop = p.Position.Y - releasePosition.Y;
p.Tick(.05, world);
Check("release accelerates straight down before the contact frame",
    firstDrop > 0 && p.Position.Y - releasePosition.Y > firstDrop * 2 &&
    p.Position.X == releasePosition.X && p.AnimationAction == ActionKind.Dragged);
p.Tick(.051, world);
var contactPosition = p.Position;
Check("contact starts its own playback at the settled position",
    p.AnimationAction == ActionKind.Land && p.AnimationTime is >= 0 and < .01 &&
    Math.Abs(contactPosition.Y - releasePosition.Y - p.CharacterHeight * .075) < .0001);
Advance(p, .8);
Check("landing plays before the stationary tidy sequence",
    p.Action == ActionKind.Tidy && p.Position == contactPosition);
p = Create();
p.BeginDrag();
p.DragTo(releasePosition with { Y = area.Bottom - 9 });
p.EndDrag();
p.Tick(.15, world);
Check("a short release near the work area edge stops at the floor",
    p.AnimationAction == ActionKind.Land && p.Position.Y == area.Bottom - 6);
p.BeginDrag();
p.EndDrag();
Check("release at the floor starts contact immediately", p.AnimationAction == ActionKind.Land);
p=Create();p.BeginPeek(EdgeSide.Bottom);Advance(p,2);Check("bottom peek reveals head first",p.Reveal is >.4 and <.5);p.DiscoverPeek();Check("being discovered withdraws",p.Action==ActionKind.EdgeHide);Advance(p,10);Check("withdrawn pet reappears",p.Action is ActionKind.EdgePeek or ActionKind.EdgeReturn);p.Home();Check("home clears edge sequence",p.Reveal==1&&p.Action==ActionKind.Idle);
p=Create();p.State.Affection=.85;p.BeginPeek(EdgeSide.Left);Advance(p,2);p.DiscoverPeek();Check("friendly peek accepts discovery",p.Action==ActionKind.EdgeReturn);
p=Create();p.SetPosition(new Vec(-1500,700));p.BeginPeek(EdgeSide.Left);var edgeAnchor=p.Position;Advance(p,2);p.BeginTouch(BodyZone.Head);Check("edge headpat emerges before pet pose",p.Action==ActionKind.EdgeReturn);Advance(p,1.5);Check("held edge headpat finishes emergence without teleport",p.Action==ActionKind.Pet&&p.Position==edgeAnchor);p.EndTouch();
p=Create();p.Feed(true);double energy=p.State.Energy;p.Feed(true);Check("food cooldown blocks duplicate effects",p.State.Energy==energy);Check("coffee improves energy",energy>.8);
p=Create();p.State.Annoyance=1;p.State.Mood=.1;Advance(p,300);Check("annoyance recovers with time",p.State.Annoyance<.05&&p.State.Mood>.3);
p=Create();p.Paused=true;var before=p.Position;Advance(p,10);Check("pause freezes time and position",p.Time==0&&p.Position==before);
p=Create();p.BeginTouch(BodyZone.Head);p.EndTouch();Check("quick head click is friendly",p.State.Affection>.5);
p=new PetEngine(new PetSettings(),new DesktopArea(0,0,160,160),42){CharacterHeight=600};p.Force(ActionKind.Walk);p.Tick(.5,world);p.Home();p.BeginPeek(EdgeSide.Left);p.Tick(1,world);Check("small displays and oversized scale remain recoverable",double.IsFinite(p.Position.X));
p=Create();p.State.Energy=.02;p.State.Sleepiness=.99;for(int i=0;i<8&&!p.Events.Any(e=>e.Action==ActionKind.Yawn);i++)p.Decide();Check("low energy leads to rest",p.Events.Any(e=>e.Action==ActionKind.Yawn));
p=Create();p.State.Energy=.1;p.State.Sleepiness=.95;p.Force(ActionKind.Sleep);
Check("side sleep preview starts in the lying pose immediately",p.Action==ActionKind.Sleep && p.ActionTime==0);
Advance(p,8.2);Check("side sleep preview wakes up even when she's tired",p.Action==ActionKind.Wake);

p=Create();
p.BeginDrag();p.EndDrag();Advance(p,.9);
Check("normal landing leaves time for both uniform adjustments",p.Action==ActionKind.Tidy && p.Duration>=2.25);
Advance(p,2.55);
Check("uniform adjustment finishes after landing",p.Action==ActionKind.Idle);
foreach (var device in new[]{ActionKind.UseComputer,ActionKind.UsePhone})
{
    p=Create();
    p.Force(device);
    var place=p.Position;
    Advance(p,2.2);
    Check($"{device} can be previewed and plays in place",p.Action==device && p.Position==place && p.Duration>=8);
}

int CountMovement(BehaviorMode mode){var pet=Create(15,mode);int n=0;pet.ActionChanged+=e=>{if(e.Action is ActionKind.Walk or ActionKind.Run or ActionKind.Seek)n++;};for(int i=0;i<7200;i++)pet.Tick(1,world);return n;}
int quiet=CountMovement(BehaviorMode.Quiet),play=CountMovement(BehaviorMode.Playful);Check($"mode changes actual decisions (quiet={quiet}, playful={play})",play>quiet*2);
p=Create();p.State.Energy=.1;p.State.Sleepiness=.95;p.Settings.ChaseCursor=false;
var observedAutonomousActions = new HashSet<ActionKind>();
p.ActionChanged += e => observedAutonomousActions.Add(e.Action);
for(int i=0;i<172800;i++)
{
    p.Tick(1,world with{Cursor=new Vec(9999,9999),Hour=(i/3600)%24,UserIdleSeconds=i%600});
    if(!double.IsFinite(p.Position.X)||p.Position.Y<area.Top||p.Position.Y>area.Bottom||p.State.Energy<0||p.State.Energy>1)
        throw new Exception("invalid long run");
}
Check("48-hour simulation stays bounded and active",p.Time>=172799&&p.Events.Count<=80&&p.Action!=ActionKind.Dragged);
var cursorActions = new[]
{
    ActionKind.Backstep,ActionKind.Surprised,ActionKind.Seek,ActionKind.Pet,ActionKind.Tickle,ActionKind.Evade,
    ActionKind.Dragged,ActionKind.Land,ActionKind.TickleRecover,ActionKind.GuardWaist,ActionKind.Dizzy,ActionKind.DockWave,
    ActionKind.TickleFlee
};
var autonomousActions = Enum.GetValues<ActionKind>().Except(cursorActions).ToArray();
var missingAutonomousActions = autonomousActions.Except(observedAutonomousActions).ToArray();
Check($"autonomous mode reaches all {autonomousActions.Length} non-pointer actions without manual commands" +
    (missingAutonomousActions.Length==0?"":$" (missing {string.Join(", ",missingAutonomousActions)})"),
    missingAutonomousActions.Length==0 && !p.IsDocked);
var temp=Path.Combine(Path.GetTempPath(),"cocoa-settings-test-"+Guid.NewGuid().ToString("N"));var store=new SettingsStore(temp);var s=new PetSettings{Scale=999,Activity=double.NaN,X=double.PositiveInfinity};s.Validate();Check("invalid values normalized",s.Scale==1.8&&s.Activity==1&&s.X==null);store.Save(s);s.Mode=BehaviorMode.Playful;store.Save(s);File.WriteAllText(store.FilePath,"broken {");var loaded=store.Load();Check("corrupt JSON recovers backup",loaded.Scale==1.8&&loaded.Mode==BehaviorMode.Autonomous);Directory.Delete(temp,true);
var legacy = JsonSerializer.Deserialize<PetSettings>("{\"Version\":1,\"Theme\":\"Dark\"}", SettingsStore.JsonOptions);
Check("older preferences get a default backdrop", legacy?.Backdrop == BackdropPreference.MicaAlt);
var output=args.FirstOrDefault()??"core-tests.json";Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
File.WriteAllText(output,JsonSerializer.Serialize(new
{
    failed,checks,autonomousActions,observedAutonomousActions=observedAutonomousActions.Order().ToArray(),missingAutonomousActions
},SettingsStore.JsonOptions));
return failed==0?0:1;
