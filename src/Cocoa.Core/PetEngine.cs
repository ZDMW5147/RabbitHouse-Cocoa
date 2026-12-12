namespace Cocoa.Core;

/// <summary>Pure deterministic simulation. The host supplies time, pointer and display data.</summary>
public sealed class PetEngine
{
    private readonly Random _random;
    private readonly Queue<(ActionKind action, double seconds)> _sequence = new();
    private readonly Dictionary<ActionKind, double> _lastUsed = new();
    private readonly Queue<PetEvent> _events = new();
    private readonly DragShakeDetector _shake = new();
    private const double BrushOffSeconds = 2.25;
    private const double DockWaveSeconds = 1.38;
    private const double CatchBreathSeconds = 2.35;
    private const double TouchStartleGrace = 1.2;
    private const double TidySeconds = 2.55;
    private const double DragFallSeconds = .15;
    private const double LandingSeconds = .8;
    private double _duration = 5, _touchAge, _touchEffect, _lastScare = -100, _lastFriendly = -100;
    private double _lastFood = -100, _lastTease = -100, _teaseMemory, _edgeStartReveal = 1;
    private double _wanderDirection = 1, _targetX;
    private double _dizzyUntil, _dizzyAnchorX;
    private double _dragFallSeconds, _dragFallDistance;
    private double _startleSuppressedUntil;
    private BodyZone _touch;
    private bool _touchActive, _scareReady;
    private WorldSnapshot _world = new(new Vec(-10000, -10000), 0, 0, 12);

    public PetSettings Settings { get; }
    public InternalState State { get; } = new();
    public DesktopArea Area { get; private set; }
    public Vec Position { get; private set; }
    public Vec Cursor => _world.Cursor;
    public ActionKind Action { get; private set; } = ActionKind.Idle;
    public double Time { get; private set; }
    public double ActionTime { get; private set; }
    public bool IsFallingFromDrag => ActionTime < _dragFallSeconds;
    public ActionKind AnimationAction => IsFallingFromDrag ? ActionKind.Dragged : Action;
    public double AnimationTime => Math.Max(0, ActionTime - _dragFallSeconds);
    public double Duration => _duration;
    public double Progress => Math.Clamp(ActionTime / Math.Max(.01, _duration), 0, 1);
    public int Facing { get; private set; } = 1;
    public bool Paused { get; set; }
    public bool IsTouching => _touchActive;
    public bool IsFallen { get; private set; }
    public double TouchAge => _touchAge;
    public int ReactionVariant { get; private set; }
    public EdgeSide PeekSide { get; private set; } = EdgeSide.Bottom;
    public double Reveal { get; private set; } = 1;
    public bool IsAtEdge => IsDocked || Action is ActionKind.EdgePeek or ActionKind.EdgeHide or ActionKind.EdgeReturn;
    public double EdgeEntryBlend => Action == ActionKind.EdgeHide && _edgeStartReveal == 1
        ? Smooth(ActionTime / .3) : 1;
    public bool IsDocked { get; private set; }
    public bool IsDizzy => DizzyRemaining > 0;
    public double DizzyRemaining => Math.Max(0, _dizzyUntil - Time);
    public bool IsGuardingWaist => Action == ActionKind.GuardWaist && ActionTime >= .22;
    public bool IsClimbing => Action is ActionKind.ClimbUp or ActionKind.ClimbDown;
    public double ClimbStartY { get; private set; }
    public double ClimbTargetY { get; private set; }
    public double ClimbRungSpacing { get; private set; }
    public double ClimbCycle => IsClimbing ? Math.Abs(Position.Y - ClimbStartY) / (2 * ClimbRungSpacing) : 0;
    public bool CanTrip => !Paused && Settings.Tripping &&
        Action is ActionKind.Walk or ActionKind.Run or ActionKind.Seek or ActionKind.Backstep;
    public double CharacterHeight { get; set; } = 260;
    public string Reason { get; private set; } = "刚来到你的桌面";
    public string Bubble { get; private set; } = "Rabbit House，今天也开门啦♪";
    public double BubbleUntil { get; private set; } = 6;
    public IReadOnlyList<DecisionScore> LastScores { get; private set; } = [];
    public IReadOnlyCollection<PetEvent> Events => _events;
    public event System.Action<PetEvent>? ActionChanged;

    public PetEngine(PetSettings settings, DesktopArea area, int seed = 0)
    {
        Settings = settings; settings.Validate(); Area = area;
        _random = seed == 0 ? new Random() : new Random(seed);
        Position = area.Clamp(new Vec(settings.X ?? (area.Left + area.Width * .72), settings.Y ?? (area.Bottom - 6)), 80);
        _targetX = Position.X;
    }

    public void Tick(double dt, WorldSnapshot world)
    {
        if (!double.IsFinite(dt) || dt <= 0 || Paused) return;
        // Substeps preserve sequence order and boundary checks after slow frames.
        var remaining = Math.Min(dt, 60);
        var previousCursor = _world.Cursor;
        bool wasHeld = _world.PointerHeld || _touchActive;
        _world = world;
        if (Action == ActionKind.Dragged && _shake.Sample(world.Cursor, remaining, world.DpiScale))
        {
            if (!IsDizzy)
            {
                Tease(.075);
                Say("呜……头有点晕，慢一点呀。", 3.2);
            }
            _dizzyUntil = Time + 3.2;
        }
        while (remaining > .000001)
        {
            var step = Math.Min(.1, remaining);
            Advance(step); remaining -= step;
        }
        // Evaluate actual pointer samples once. The timer's simulation substeps
        // do not represent additional mouse movement.
        if (wasHeld || world.PointerHeld || _touchActive)
            SuppressStartle();
        else
            TryStartle(previousCursor);
    }

    private void Advance(double dt)
    {
        Time += dt; ActionTime += dt;
        UpdateState(dt);
        if (_touchActive) UpdateTouch(dt);
        UpdateMovement(dt);
        if (Action != ActionKind.Dragged && (!_touchActive || Action==ActionKind.EdgeReturn) && ActionTime >= _duration)
        {
            if (_sequence.TryDequeue(out var next)) Start(next.action, next.seconds, Reason, false);
            else Decide();
        }
        State.Normalize();
    }

    private void SuppressStartle()
    {
        _startleSuppressedUntil = Time + TouchStartleGrace;
        _scareReady = false;
    }

    private void TryStartle(Vec previousCursor)
    {
        if (Time < _startleSuppressedUntil) return;
        var center = Position - new Vec(0, CharacterHeight * .55);
        double distance = center.Distance(_world.Cursor);
        if (distance >= CharacterHeight * 1.2) _scareReady = true;
        if (!_scareReady || Time - _lastScare <= 16 || distance >= CharacterHeight * .55 ||
            _world.CursorSpeed / Math.Max(1, _world.DpiScale) <= 1500 ||
            IsAtEdge || IsFallen || IsClimbing ||
            Action is ActionKind.Pet or ActionKind.Tickle or ActionKind.Evade or ActionKind.TickleFlee or ActionKind.Dragged or
                ActionKind.Sleep or ActionKind.Land or ActionKind.BrushOff or ActionKind.GuardWaist or
                ActionKind.TickleRecover or ActionKind.Dizzy or ActionKind.CatchBreath)
            return;

        bool aimingAtFeet = CanTrip && _world.Cursor.Y >= Position.Y - CharacterHeight * .3 &&
            Math.Abs(_world.Cursor.X - Position.X) <= CharacterHeight * .38;
        double before = center.Distance(previousCursor);
        double travel = previousCursor.Distance(_world.Cursor);
        if (aimingAtFeet || before < CharacterHeight * .55 ||
            before - distance < Math.Max(CharacterHeight * .08, travel * .35))
            return;

        _scareReady = false;
        _lastScare = Time;
        double approachSide = previousCursor.X - Position.X;
        if (Math.Abs(approachSide) > 2) Facing = Math.Sign(approachSide);
        Sequence("光标突然快速靠近，先退开一步", (ActionKind.Backstep, 1), (ActionKind.Surprised, 1.2));
        Say("哇！吓我一跳……", 2.5);
    }

    private void UpdateState(double dt)
    {
        bool sleeping = Action is ActionKind.Sleep or ActionKind.Doze;
        bool resting = sleeping || Action is ActionKind.Sit or ActionKind.LegSwing;
        bool moving = IsClimbing || Action is ActionKind.Walk or ActionKind.Run or ActionKind.Seek or ActionKind.Evade or ActionKind.TickleFlee;
        State.Energy += dt * (sleeping ? .0012 : resting ? .00025 : moving ? -.00042 : -.00012);
        State.Sleepiness += dt * (sleeping ? -.0014 : (_world.Hour is >= 23 or < 7 ? .00032 : .00012));
        State.Mood += (.72 - State.Mood) * dt / 550;
        State.Annoyance = Math.Max(0, State.Annoyance - dt / 160);
        State.Affection += (.5 - State.Affection) * dt / 3600;
        State.Curiosity += (.58 - State.Curiosity) * dt / 210;
        State.Boredom += dt * (moving || IsAtEdge ? -.014 : _touchActive ? -.035 : .002);
        _teaseMemory = Math.Max(0, _teaseMemory - dt / 75);
    }

    private void UpdateMovement(double dt)
    {
        if (IsDocked) return;
        if (Action == ActionKind.Land && ActionTime - dt < _dragFallSeconds && _dragFallSeconds > 0)
        {
            // Continue from the held position until the first contact frame.
            double from = Math.Max(0, (ActionTime - dt) / _dragFallSeconds);
            double to = Math.Min(1, ActionTime / _dragFallSeconds);
            double distance = _dragFallDistance * (to * to - from * from);
            double remaining = Math.Max(0, Area.Bottom - 6 - Position.Y);
            Position = new Vec(Position.X, Position.Y + Math.Min(distance, remaining));
        }
        else if (IsClimbing)
        {
            // Ease the first and last step while keeping a steady pace between rungs.
            double t = Progress;
            const double ramp = .14;
            double travel = t < ramp ? t * t / (2 * ramp) :
                t > 1 - ramp ? 1 - ramp - (1 - t) * (1 - t) / (2 * ramp) : t - ramp / 2;
            Position = new Vec(Position.X, Lerp(ClimbStartY, ClimbTargetY, travel / (1 - ramp)));
        }
        else if (Action == ActionKind.Dizzy)
        {
            double strength = Math.Clamp(Math.Min(ActionTime * 7, (1 - Progress) * 3.5), 0, 1);
            double sway = Math.Sin(ActionTime * Math.Tau / 1.23) * CharacterHeight * .036 * strength;
            Position = new Vec(ClampX(_dizzyAnchorX + sway, CharacterHeight * .3), Position.Y);
        }
        else if (Action is ActionKind.Walk or ActionKind.Run or ActionKind.Seek or ActionKind.Evade or ActionKind.TickleFlee or ActionKind.Backstep)
        {
            double speed = CharacterHeight * (Action switch
            {
                ActionKind.Run or ActionKind.Evade or ActionKind.TickleFlee => .48,
                ActionKind.Backstep => .23,
                _ => .21
            });
            if (Action == ActionKind.Seek && Settings.ChaseCursor)
                _targetX = ClampX(_world.Cursor.X, CharacterHeight * .4);
            var delta = _targetX - Position.X;
            _wanderDirection = Math.Abs(delta) > 3 ? Math.Sign(delta) : _wanderDirection;
            if (Action != ActionKind.Backstep) Facing = (int)_wanderDirection;
            var x = Position.X + Math.Sign(delta) * Math.Min(Math.Abs(delta), dt * speed);
            Position = Area.Clamp(new Vec(x, Position.Y), CharacterHeight * .3);
            if (Math.Abs(delta) < 4 && ActionTime > .5) _duration = Math.Min(_duration, ActionTime + .1);
        }
        if (Action == ActionKind.EdgePeek)
        {
            // Hidden -> head -> half body. A later EdgeReturn completes emergence.
            Reveal = ActionTime < 1 ? Lerp(0, .46, Smooth(ActionTime)) :
                ActionTime < 4 ? .46 : ActionTime < 5 ? Lerp(.46, .75, Smooth(ActionTime - 4)) : .75;
        }
        else if (Action == ActionKind.EdgeHide)
        {
            Reveal = Lerp(_edgeStartReveal, 0, Smooth(ActionTime / .7));
        }
        else if (Action == ActionKind.EdgeReturn)
        {
            Reveal = Lerp(_edgeStartReveal, 1, Smooth(Progress));
        }
        else Reveal = 1;
    }

    public void Decide()
    {
        if (_touchActive || Action == ActionKind.Dragged) return;
        if (IsDocked)
        {
            if (Action == ActionKind.DockWave && Progress >= 1)
                Start(ActionKind.EdgePeek, double.MaxValue, "扶着屏幕边缘陪着你", docked: true);
            return;
        }
        if (IsClimbing && Progress >= 1)
        {
            Start(ActionKind.Idle, 3, "到了，站稳歇一歇");
            return;
        }
        if (Action == ActionKind.EdgeHide)
        {
            BeginPeek(PeekSide, false); return;
        }
        if (Action == ActionKind.EdgePeek)
        {
            Start(ActionKind.EdgeReturn, 1.5, "鼓起勇气钻出来"); return;
        }
        if (Action == ActionKind.EdgeReturn)
        {
            Position=Area.Clamp(Position,CharacterHeight*.4);Reveal=1;
            Start(ActionKind.Wave, 1.8, "重新回到桌面"); return;
        }
        if (Action == ActionKind.Sleep && State.Energy < .88 && State.Sleepiness > .12)
        {
            Start(ActionKind.Sleep, 25, "再睡一会儿", false); return;
        }
        if (Action is ActionKind.Sleep or ActionKind.Doze)
        {
            Sequence("休息好了，慢慢醒来", (ActionKind.Wake, 2.4), (ActionKind.Stretch, 2.4), (ActionKind.Idle, 4)); return;
        }
        if (_world.PointerHeld) return;

        var quiet = Settings.Mode == BehaviorMode.Quiet;
        var playful = Settings.Mode == BehaviorMode.Playful;
        var activity = Settings.Activity * (quiet ? .25 : playful ? 1.65 : 1);
        var c = State;
        var candidates = new List<DecisionScore>
        {
            new(ActionKind.Idle, quiet ? 2.6 : .6, "安静陪着你"),
            new(ActionKind.Look, .35 + c.Curiosity * .5, "看看桌面有没有新鲜事"),
            new(ActionKind.Tilt, .22 + c.Curiosity * .3, "想起一件有趣的小事"),
            new(ActionKind.Daydream, quiet ? .8 : .18, "发会儿呆也很好"),
            new(ActionKind.Groom, .2, "整理一下头发"),
            new(ActionKind.Stretch, .15 + (1 - c.Energy) * .3, "活动一下身体"),
            new(ActionKind.Walk, activity * (.3 + c.Boredom * 2) * c.Energy * (1 - c.Annoyance), "无聊了，去附近走走"),
            new(ActionKind.Run, activity * c.Energy * c.Mood * .18, "今天精神很好"),
            new(ActionKind.Sit, .15 + (1 - c.Energy) * 2.5 + (quiet ? .9 : 0), "坐下来歇歇脚"),
            new(ActionKind.Yawn, c.Sleepiness * c.Sleepiness * 1.4, "有点犯困"),
            new(ActionKind.Wave, activity * c.Affection * .38 * (Time - _lastFriendly > 35 ? 1 : .05), "想跟你打个招呼"),
            new(ActionKind.Jump, activity * c.Mood * c.Energy * .1, "突然有一点小兴奋"),
            new(ActionKind.Proud, c.Mood * .12, "今天也元气满满"),
            new(ActionKind.Tidy, .16, "制服要穿得整整齐齐"),
        };
        if (c.Energy < .28 || c.Sleepiness > .8)
            candidates.Add(new(ActionKind.Sleep, 8 + (1 - c.Energy) * 6, "有点累了，想侧躺睡一会儿"));
        if (c.Annoyance > .4)
            candidates.Add(new(ActionKind.Evade, c.Annoyance * 8, "刚才被捉弄，先和光标保持一点距离"));
        if (Settings.ChaseCursor && _world.UserIdleSeconds < 60 && c.Annoyance < .3 && !quiet)
            candidates.Add(new(ActionKind.Seek, activity * c.Affection * c.Curiosity * 1.2, "你还在忙吗？想靠近看看"));
        if (c.Energy > .37 && c.Sleepiness < .72 && c.Annoyance < .4 && !IsDizzy &&
            Math.Min(TimeSince(ActionKind.ClimbUp), TimeSince(ActionKind.ClimbDown)) > (quiet ? 62 : 14))
        {
            double climbScore = activity * c.Energy * (.63 + c.Curiosity * 1.35 + c.Boredom * .6);
            if (ClimbRoom(ActionKind.ClimbUp) >= CharacterHeight * .48)
                candidates.Add(new(ActionKind.ClimbUp, climbScore, "想爬高一点，看看上面有什么"));
            if (ClimbRoom(ActionKind.ClimbDown) >= CharacterHeight * .48)
                candidates.Add(new(ActionKind.ClimbDown, climbScore, "换到下面看看"));
        }
        var nearbyEdge = Settings.EdgePeeking && Time > 30 && TimeSince(ActionKind.EdgePeek) > (quiet ? 150 : 80)
            ? NearbyPeekSide() : null;
        if (nearbyEdge.HasValue)
            candidates.Add(new(ActionKind.EdgePeek, (.2 + c.Curiosity * .6) * (c.Annoyance > .4 ? 2 : 1), "走到屏幕边缘，悄悄探头"));
        if (_world.UserIdleSeconds > 300)
        {
            candidates.Add(new(ActionKind.Doze, .6 + c.Sleepiness * 2, "你离开了一会儿，打个盹等你"));
            candidates.RemoveAll(s => s.Action == ActionKind.Seek);
        }
        if (Settings.Mode == BehaviorMode.Autonomous) AddAutonomousActions(candidates);

        // Utility scores depend on needs and context; bounded weighted sampling adds variation.
        var scores = candidates.Select(s => s with
        {
            Score = Math.Max(.001, s.Score * (TimeSince(s.Action) < 20 ? .12 : 1))
        }).ToList();
        LastScores = scores.OrderByDescending(s => s.Score).ToArray();
        double needle = _random.NextDouble() * scores.Sum(s => s.Score);
        var selected = scores[^1];
        foreach (var score in scores) { needle -= score.Score; if (needle <= 0) { selected = score; break; } }
        switch (selected.Action)
        {
            case ActionKind.Sleep:
                Sequence(selected.Reason, (ActionKind.Yawn, 2.4), (ActionKind.Sit, 1.2), (ActionKind.Doze, 4), (ActionKind.Sleep, 25));
                Say("稍微……休息一下……Zzz", 3); break;
            case ActionKind.Sit:
                Sequence(selected.Reason, (ActionKind.Sit, 1.5), (ActionKind.LegSwing, Next(8, 20)), (ActionKind.Wake, 2)); break;
            case ActionKind.EdgePeek when nearbyEdge is { } side:
                PeekSide = side;
                Reveal = 1;
                Start(ActionKind.EdgeHide, 1.1, selected.Reason);
                break;
            case ActionKind.ClimbUp:
            case ActionKind.ClimbDown:
                StartClimb(selected.Action, selected.Reason); break;
            case ActionKind.Evade: RunAway(ActionKind.Evade, selected.Reason); break;
            case ActionKind.Stumble: BeginStumble(fromTouch: false); break;
            case ActionKind.Coffee:
            case ActionKind.Bread:
                Eat(selected.Action == ActionKind.Coffee, gifted: false); break;
            case ActionKind.CatchBreath:
                Start(ActionKind.CatchBreath, CatchBreathSeconds, selected.Reason); break;
            case ActionKind.Yawn:
                Sequence(selected.Reason, (ActionKind.Yawn, 2.4), (ActionKind.Doze, 7), (ActionKind.Wake, 2)); break;
            case ActionKind.Doze:
                Sequence(selected.Reason, (ActionKind.Sit, 1.5), (ActionKind.Doze, 15)); break;
            default:
                double duration = selected.Action switch
                {
                    ActionKind.Idle or ActionKind.Daydream => Next(6, 15) / Math.Max(.5, activity),
                    ActionKind.Walk or ActionKind.Seek => Next(4, 8), ActionKind.Run => Next(2, 4),
                    ActionKind.Look => 3, ActionKind.Stretch => 2.8, ActionKind.Turn => .8,
                    ActionKind.Tidy => TidySeconds, ActionKind.UseComputer or ActionKind.UsePhone => Next(8, 15),
                    _ => Next(1.8, 3.5)
                };
                Start(selected.Action, duration, selected.Reason);
                if (selected.Action is ActionKind.Wave or ActionKind.Seek) { _lastFriendly = Time; Say("我在这里哦♪", 2.2); }
                break;
        }
    }

    private void AddAutonomousActions(List<DecisionScore> candidates)
    {
        var c = State;
        if (Action is ActionKind.Look or ActionKind.Walk or ActionKind.Run)
            candidates.Add(new(ActionKind.Turn, .24 + c.Curiosity * .45, "转身看看另一边"));
        if (c.Mood > .65)
            candidates.Add(new(ActionKind.Happy, c.Mood * .42, "想起开心的事"));
        if (c.Curiosity > .53)
            candidates.Add(new(ActionKind.Confused, c.Curiosity * .48, "有件小事还没想明白"));
        if (c.Annoyance < .32 && (Action == ActionKind.Look || c.Affection > .63))
            candidates.Add(new(ActionKind.Shy, c.Affection * .34, "想打招呼，又有一点害羞"));
        if (Action == ActionKind.Run)
            candidates.Add(new(ActionKind.CatchBreath, .48 + (1 - c.Energy) * .5, "小跑完，停下来喘口气"));
        if (Settings.Tripping && Time > 60 && TimeSince(ActionKind.Fall) > 180 &&
            Action is ActionKind.Walk or ActionKind.Run)
            candidates.Add(new(ActionKind.Stumble, .08 + (1 - c.Energy) * .27, "走路时没站稳"));

        if (c.Sleepiness < .77 && c.Annoyance < .32)
        {
            if (TimeSince(ActionKind.UsePhone) > 60)
                candidates.Add(new(ActionKind.UsePhone, .16 + c.Boredom * .34, "想停下来专心看一会儿"));
            double sideRoom = Math.Min(Position.X - Area.Left, Area.Right - Position.X);
            if (c.Energy > .34 && sideRoom >= CharacterHeight * .31 && TimeSince(ActionKind.UseComputer) > 90)
                candidates.Add(new(ActionKind.UseComputer, .15 + c.Curiosity * .38, "想坐到桌前专心研究一会儿"));
        }

        if (Time <= 75 || Time - _lastFood <= 180 || c.Sleepiness >= .77) return;
        double snack = .08 + (1 - c.Energy) * .88 + c.Boredom * .12;
        candidates.Add(new(ActionKind.Bread, snack, "想休息一下，吃一口面包"));
        if (_world.Hour is >= 6 and < 18)
            candidates.Add(new(ActionKind.Coffee, snack, "休息一下，喝口咖啡"));
    }

    public void BeginTouch(BodyZone zone)
    {
        if (Paused || zone == BodyZone.None || Action is ActionKind.Dragged or ActionKind.Dizzy or ActionKind.CatchBreath) return;
        SuppressStartle();
        if (IsDocked)
        {
            Start(ActionKind.EdgeReturn, 1.3, "被你点到，从屏幕边缘钻出来");
            return;
        }
        if (IsFallen || Action == ActionKind.BrushOff) return;
        if (zone == BodyZone.Feet)
        {
            if (CanTrip) BeginStumble(fromTouch: true);
            else Force(ActionKind.Confused);
            return;
        }
        if (zone == BodyZone.Waist)
        {
            if (!Settings.Tickling) return;
            if (IsGuardingWaist)
            {
                Say("哼，护住了……这次挠不到啦。", 2.1);
                return;
            }
        }
        if (zone == BodyZone.Body) { Force(ActionKind.Wave); return; }
        bool tickledAgain = zone == BodyZone.Waist &&
            (Action is ActionKind.TickleRecover or ActionKind.GuardWaist || Action == ActionKind.Tickle && !_touchActive);
        _touch = zone; _touchActive = true; _touchAge = 0; _touchEffect = 0;
        ReactionVariant = tickledAgain ? 1 : 0;
        if(IsAtEdge&&zone==BodyZone.Head)
        {
            Start(ActionKind.EdgeReturn,1.3,"探头时被温柔摸到，慢慢钻出来");
            _sequence.Enqueue((ActionKind.Pet,30));
        }
        else Start(zone == BodyZone.Head ? ActionKind.Pet : ActionKind.Tickle, 30,
            zone == BodyZone.Head ? "你轻轻摸了摸头" : tickledAgain ? "还没护住腰侧，又被挠到了" : "腰侧被轻轻挠痒");
        if(zone==BodyZone.Head){State.Mood+=.02;State.Affection+=.01;State.Annoyance-=.03;_lastFriendly=Time;}
        else Tease(tickledAgain ? .11 : .07);
        State.Normalize();
        Say(zone == BodyZone.Head ? (State.Annoyance > .4 ? "唔……轻一点哦。" : "嘿嘿，好舒服♪") :
            tickledAgain ? "呀！又、又被挠到了……哈哈！" : "啊哈哈……好痒呀！", 2.6);
    }

    private void BeginStumble(bool fromTouch)
    {
        if (fromTouch) Tease(.2);
        ReactionVariant = _random.Next(2);
        Sequence(fromTouch ? "走路时脚边被碰到" : "走路时没站稳",
            (ActionKind.Stumble, .7), (ActionKind.Fall, 1.5),
            (ReactionVariant == 0 ? ActionKind.Sad : ActionKind.Angry, 2),
            (ActionKind.Recover, 1.6), (ActionKind.BrushOff, BrushOffSeconds));
        Say(!fromTouch ? "呜……得小心一点了。" :
            ReactionVariant == 0 ? "呜……下次要接住我哦。" : "不可以绊我啦！", 3.3);
    }

    private void UpdateTouch(double dt)
    {
        _touchAge += dt; _touchEffect += dt;
        if (_touchEffect >= .5)
        {
            _touchEffect -= .5;
            if (_touch == BodyZone.Head)
            {
                State.Mood += .015; State.Affection += .009; State.Annoyance -= .03; State.Boredom -= .08;
                _lastFriendly = Time;
                if (_touchAge > 2 && _touchAge < 2.6) Say("可以再摸一会儿吗……？", 2.5);
            }
            else
            {
                Tease(.025 + _touchAge * .006);
                if (_touchAge > 2.5) Say("等、等一下……哈哈！", 2);
            }
        }
        if (_touch == BodyZone.Waist && (_touchAge > 4 || _teaseMemory > 1.1 || State.Annoyance > .65))
        {
            _touchActive = false; _touch = BodyZone.None;
            if (State.Affection > .72 && State.Annoyance < .6 && _teaseMemory < 1.1)
                Start(ActionKind.GuardWaist, 3.5, "笑够啦，先用手臂护住腰");
            else
            {
                RunAway(ActionKind.TickleFlee, "挠痒持续太久，慌忙跑开");
                Say("休息一下，不许再挠啦～", 3);
            }
        }
    }

    public void EndTouch()
    {
        SuppressStartle();
        if (!_touchActive) return;
        var head = _touch == BodyZone.Head;
        _touchActive = false; _touch = BodyZone.None;
        if(Action==ActionKind.EdgeReturn)
        {
            _sequence.Clear();_sequence.Enqueue((ActionKind.Happy,2));_sequence.Enqueue((ActionKind.Idle,4));return;
        }
        if (!head && Action == ActionKind.Tickle)
        {
            if (!Settings.Tickling) Start(ActionKind.Idle, 4, "安静陪着你");
            else FinishTickling();
            return;
        }
        Sequence("被温柔对待后很安心", (State.Affection > .7 ? ActionKind.Shy : ActionKind.Happy, 2), (ActionKind.Idle, 4));
    }

    private void FinishTickling()
    {
        double laughTime = ReactionVariant == 1 ? .86 : .65;
        bool protect = ReactionVariant == 1 || _touchAge > 1.05 || State.Annoyance > .28;
        var follow = protect ? (ActionKind.GuardWaist, 3.5) : (ActionKind.TickleRecover, 2.35);
        if (ActionTime >= laughTime)
        {
            Sequence("挠痒结束了", follow, (ActionKind.Idle, 4));
            return;
        }
        // A short tap still gets a complete laugh before the follow-up starts.
        _duration = laughTime;
        _sequence.Clear();
        _sequence.Enqueue(follow);
        _sequence.Enqueue((ActionKind.Idle, 4));
    }

    public void BeginDrag(Vec? cursor = null)
    {
        SuppressStartle();
        _touchActive = false; _touch = BodyZone.None;
        _shake.Reset(cursor ?? _world.Cursor);
        Start(ActionKind.Dragged, double.MaxValue, "被拎住后背衣服");
        if (!IsDizzy) Say("欸？要带我去哪里呀？", 2.5);
    }
    public void DragTo(Vec position) { if (Action == ActionKind.Dragged) Position = position; }
    public void EndDrag(EdgeSide? dockSide = null)
    {
        if (Action != ActionKind.Dragged) return;
        SuppressStartle();
        if (Settings.EdgePeeking && dockSide is EdgeSide.Left or EdgeSide.Right or EdgeSide.Bottom)
        {
            StartPeek(dockSide.Value, say: false, docked: true);
            return;
        }
        Position = Area.Clamp(Position, CharacterHeight * .3);
        if (IsDizzy)
        {
            StartDizzy(Math.Max(2.45, DizzyRemaining));
            return;
        }
        double maximumDrop = CharacterHeight * .075;
        double drop = Math.Clamp(Area.Bottom - 6 - Position.Y, 0, maximumDrop);
        double fallSeconds = drop > 0 ? DragFallSeconds * Math.Sqrt(drop / maximumDrop) : 0;
        Sequence("轻轻放下，屈膝站稳", (ActionKind.Land, LandingSeconds + fallSeconds),
            (ActionKind.Tidy, TidySeconds), (ActionKind.Idle, 4));
        _dragFallDistance = drop;
        _dragFallSeconds = fallSeconds;
    }
    public void SetArea(DesktopArea area, bool home = false)
    {
        if (Area != area) SuppressStartle();
        Area = area;
        if (home || IsAtEdge) Home();
        else Position = Area.Clamp(Position, CharacterHeight * .3);
    }
    public void Home()
    {
        SuppressStartle();
        _touchActive = false; Reveal = 1; _sequence.Clear();
        Position = new Vec(ClampX(Position.X,CharacterHeight*.4), Area.Bottom - 6);
        Start(ActionKind.Idle, 5, "回到安全的桌面位置");
    }
    public void SetPosition(Vec position) => Position = Area.Clamp(position, CharacterHeight * .3);

    public void BeginPeek(EdgeSide side, bool say = true) => StartPeek(side, say, docked: false);

    private EdgeSide? NearbyPeekSide()
    {
        if (Position.Y >= Area.Top + Math.Min(CharacterHeight, Area.Height * .8))
        {
            double sideReach = CharacterHeight * .51;
            if (Area.DistanceToEdge(Position, EdgeSide.Left) <= sideReach) return EdgeSide.Left;
            if (Area.DistanceToEdge(Position, EdgeSide.Right) <= sideReach) return EdgeSide.Right;
        }
        return Area.DistanceToEdge(Position, EdgeSide.Bottom) <= CharacterHeight * .11
            ? EdgeSide.Bottom : null;
    }

    public void GreetFromDock()
    {
        if (!Paused && IsDocked && Action == ActionKind.EdgePeek)
            Start(ActionKind.DockWave, DockWaveSeconds, "扶着屏幕边缘挥手", docked: true);
    }

    private void StartPeek(EdgeSide side, bool say, bool docked)
    {
        if (side == EdgeSide.Top) side = EdgeSide.Bottom;
        _touchActive = false;
        PeekSide = side;
        Reveal = docked ? .55 : 0;
        if(side==EdgeSide.Left)Position=new Vec(ClampX(Area.Left,CharacterHeight*.4),Math.Clamp(Position.Y,Area.Top+Math.Min(CharacterHeight,Area.Height*.8),Area.Bottom-6));
        if(side==EdgeSide.Right)Position=new Vec(ClampX(Area.Right,CharacterHeight*.4),Math.Clamp(Position.Y,Area.Top+Math.Min(CharacterHeight,Area.Height*.8),Area.Bottom-6));
        if(side==EdgeSide.Bottom)Position=new Vec(Position.X,Area.Bottom-6);
        Start(ActionKind.EdgePeek, docked ? double.MaxValue : Next(8, 12),
            docked ? "扶着屏幕边缘陪着你" : "从屏幕边缘偷偷看你", docked: docked);
        if (say) Say("偷偷看一眼……", 2);
    }
    public void DiscoverPeek()
    {
        if (Action != ActionKind.EdgePeek || IsDocked || ActionTime < 1.4 ||
            _world.PointerHeld || _touchActive || Time < _startleSuppressedUntil) return;
        if (State.Affection > .65 && State.Annoyance < .3)
        {
            Say("被你发现啦！摸摸头吗？", 3);
            Start(ActionKind.EdgeReturn, 1.4, "被熟悉的你发现，开心钻出来");
            _sequence.Enqueue((ActionKind.Pet, 2));
        }
        else
        {
            _edgeStartReveal = Reveal;
            Start(ActionKind.EdgeHide, Next(4, 8), "探头时被光标发现，害羞缩回"); Say("呀，被发现了……", 1.8);
        }
    }
    public void Feed(bool coffee)
    {
        if (Time - _lastFood < 8) { Say("慢慢吃，等我一下呀♪", 2.3); return; }
        if (Action == ActionKind.Dragged) return;
        if (IsAtEdge) Home();
        Eat(coffee, gifted: true);
    }

    private void Eat(bool coffee, bool gifted)
    {
        _lastFood = Time; _touchActive = false;
        State.Mood += gifted ? .12 : .035;
        State.Boredom -= gifted ? .2 : .08;
        if (gifted)
        {
            State.Affection += .04;
            State.Annoyance -= .12;
        }
        State.Energy += gifted ? (coffee ? .15 : .12) : .08;
        if (coffee) State.Sleepiness -= gifted ? .16 : .07;
        State.Normalize();
        string reason = gifted
            ? (coffee ? "你送来一杯咖啡" : "你送来一块面包")
            : (coffee ? "休息一下，喝口咖啡" : "想休息一下，吃一口面包");
        Sequence(reason, (coffee ? ActionKind.Coffee : ActionKind.Bread, 4.5), (ActionKind.Happy, 2));
        Say(coffee ? "咖啡的香味……最喜欢啦♪" : gifted ? "松松软软的面包！谢谢你♪" : "今天的面包也很香♪", 3.5);
    }
    public void Force(ActionKind kind)
    {
        if (Action == ActionKind.Dragged || Paused) return;
        if (kind == ActionKind.DockWave) { GreetFromDock(); return; }
        _touchActive = false;
        if (IsAtEdge) Home();
        if (kind == ActionKind.EdgePeek) { BeginPeek(EdgeSide.Bottom); return; }
        if (kind == ActionKind.Sleep)
        {
            Sequence("你邀请心爱侧躺休息", (ActionKind.Sleep, 8), (ActionKind.Wake, 2.4),
                (ActionKind.Stretch, 2.4), (ActionKind.Idle, 4));
            return;
        }
        if (kind == ActionKind.Stumble) { BeginStumble(fromTouch: false); return; }
        if (kind is ActionKind.ClimbUp or ActionKind.ClimbDown)
        {
            StartClimb(kind, "你邀请心爱爬梯子");
            return;
        }
        if (kind == ActionKind.BrushOff) { Start(kind, BrushOffSeconds, "你邀请心爱拍一拍衣服"); return; }
        if (kind == ActionKind.Dizzy) { StartDizzy(2.8); return; }
        if (kind == ActionKind.CatchBreath) { Start(kind, CatchBreathSeconds, "站在原地缓一缓"); return; }
        if (kind == ActionKind.TickleFlee) { RunAway(kind, "你邀请心爱试演被挠后跑开"); return; }
        Start(kind, kind switch
        {
            ActionKind.Walk or ActionKind.Run or ActionKind.Seek or ActionKind.LegSwing => 5,
            ActionKind.Idle or ActionKind.UseComputer or ActionKind.UsePhone => 8,
            ActionKind.Tidy => TidySeconds,
            ActionKind.Backstep => 1,
            _ => 3
        }, "你邀请心爱做个小动作");
    }

    private void StartDizzy(double seconds)
    {
        _dizzyAnchorX = Position.X;
        _dizzyUntil = Time + seconds;
        Sequence("晕乎乎的，晃了几步才站稳", (ActionKind.Dizzy, seconds),
            (ActionKind.CatchBreath, CatchBreathSeconds), (ActionKind.Idle, 4));
        Say("呜……等我站稳一下。", Math.Min(seconds, 2.6));
    }

    private double ClimbRoom(ActionKind direction)
    {
        double top = Area.Top + Math.Min(CharacterHeight * 1.04, Area.Height * .85);
        return direction == ActionKind.ClimbUp ? Position.Y - top : Area.Bottom - 6 - Position.Y;
    }

    private void StartClimb(ActionKind direction, string reason)
    {
        double room = ClimbRoom(direction);
        if (room < CharacterHeight * .32)
        {
            Say(direction == ActionKind.ClimbUp ? "上面已经没地方啦。" : "已经到底啦，先往上爬吧。", 2);
            return;
        }
        ClimbRungSpacing = CharacterHeight * (38.0 / 220);
        int steps = Math.Min((int)Math.Floor(room / ClimbRungSpacing + 1e-9), _random.Next(5, 7));
        double distance = Math.Min(room, steps * ClimbRungSpacing);
        ClimbStartY = Position.Y;
        ClimbTargetY = Position.Y + (direction == ActionKind.ClimbUp ? -distance : distance);
        Start(direction, distance / (CharacterHeight * .32), reason);
    }

    private void RunAway(ActionKind kind, string reason)
    {
        int away = _world.Cursor.X < Position.X ? 1 : -1;
        double distance = CharacterHeight * 1.2;
        double margin = CharacterHeight * (kind == ActionKind.TickleFlee ? .40 : .35);
        _targetX = ClampX(Position.X + away * distance, margin);
        if (kind == ActionKind.TickleFlee && (_targetX - Position.X) * away < CharacterHeight * .06)
        {
            // The reaching hands are wider than the standing pose. Turn
            // toward the open desktop when there is no runway at this edge.
            away = -away;
            _targetX = ClampX(Position.X + away * distance, margin);
        }
        Facing = away;
        _wanderDirection = away;
        if (kind == ActionKind.TickleFlee)
            Sequence(reason, (ActionKind.TickleFlee, 3), (ActionKind.CatchBreath, CatchBreathSeconds), (ActionKind.Idle, 4));
        else
            Start(kind, 3, reason);
    }
    private void Tease(double amount)
    {
        State.Annoyance += amount; State.Mood -= amount * .4;
        _teaseMemory += amount; _lastTease = Time;
    }
    private void Sequence(string reason, params (ActionKind action, double seconds)[] sequence)
    {
        _sequence.Clear(); Start(sequence[0].action, sequence[0].seconds, reason, false);
        foreach (var item in sequence.Skip(1)) _sequence.Enqueue(item);
    }
    private void Start(ActionKind kind, double duration, string reason, bool clear = true, bool docked = false)
    {
        IsDocked = docked;
        _dragFallSeconds = _dragFallDistance = 0;
        if (kind is not (ActionKind.Dragged or ActionKind.Dizzy)) _dizzyUntil = 0;
        if (clear) _sequence.Clear();
        if (kind is ActionKind.EdgeHide or ActionKind.EdgeReturn) _edgeStartReveal = Reveal;
        Action = kind; ActionTime = 0; _duration = duration; Reason = reason; _lastUsed[kind] = Time;
        if (kind is ActionKind.Stumble or ActionKind.Fall) IsFallen = true;
        else if (kind is not (ActionKind.Sad or ActionKind.Angry or ActionKind.Recover)) IsFallen = false;
        if (kind is ActionKind.Walk or ActionKind.Run)
            _targetX = ClampX(Position.X + (_random.Next(2) == 0 ? -1 : 1) * Next(CharacterHeight * .5, CharacterHeight * 2.4),CharacterHeight*.35);
        if (kind == ActionKind.Backstep)
            _targetX = ClampX(Position.X - Facing * CharacterHeight * .24, CharacterHeight * .3);
        if(kind==ActionKind.Turn)Facing=-Facing;
        if (kind == ActionKind.Seek) _targetX = _world.Cursor.X;
        if (kind == ActionKind.TickleRecover) Say("等、等一下，让我喘口气……", 2.15);
        if (kind == ActionKind.GuardWaist) Say("哼……这次我会护好啦。", 2.75);
        if (kind == ActionKind.CatchBreath) Say("呼……让我缓一缓。", CatchBreathSeconds);
        var evt = new PetEvent(Time, kind, reason)
        {
            OutfitId = kind is ActionKind.UsePhone or ActionKind.UseComputer ? Settings.OutfitId : null
        };
        _events.Enqueue(evt); while (_events.Count > 80) _events.Dequeue();
        ActionChanged?.Invoke(evt);
    }
    private void Say(string message, double seconds) { Bubble = message; BubbleUntil = Time + seconds; }
    private double TimeSince(ActionKind kind) => _lastUsed.TryGetValue(kind, out var t) ? Time - t : 1e9;
    private double Next(double min, double max) => min + _random.NextDouble() * (max - min);
    private double ClampX(double value,double margin){margin=Math.Min(margin,Area.Width*.45);return Math.Clamp(value,Area.Left+margin,Area.Right-margin);}
    private static double Lerp(double a, double b, double t) => a + (b - a) * t;
    private static double Smooth(double t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }
}
