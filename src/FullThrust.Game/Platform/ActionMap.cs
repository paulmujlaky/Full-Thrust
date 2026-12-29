using Brutal.GlfwApi;

namespace FullThrust.Game.Platform;

public enum GameAction {

    PitchDown,
    PitchUp,
    YawLeft,
    YawRight,
    RollLeft,
    RollRight,

    ThrottleUp,
    ThrottleDown,
    FullThrottle,
    CutThrottle,

    NextStep,
    Assist,
    Catch,
    Divert,
    SwitchVehicle,

    FewerEngines,
    MoreEngines,
    Deploy,
    Hold,
    Thrusters,
    Vent,

    Camera,
    Map,
    FasterTime,
    SlowerTime,
    WarpToEvent,
    HideHud,
    Terminate,

}

// Which key does what. Everything the player does goes through here, so any of it can be moved to another key.
public sealed class ActionMap {

    private static readonly GlfwKey[] Defaults = [

        GlfwKey.W, GlfwKey.S, GlfwKey.A, GlfwKey.D, GlfwKey.Q, GlfwKey.E,
        GlfwKey.LeftShift, GlfwKey.LeftControl, GlfwKey.Z, GlfwKey.X,
        GlfwKey.Space, GlfwKey.F, GlfwKey.Enter, GlfwKey.Backspace, GlfwKey.Tab,
        GlfwKey.Minus, GlfwKey.Equal, GlfwKey.G, GlfwKey.T, GlfwKey.R, GlfwKey.V,
        GlfwKey.C, GlfwKey.M, GlfwKey.Period, GlfwKey.Comma, GlfwKey.Slash, GlfwKey.H, GlfwKey.K,

    ];

    private static readonly string[] Labels = [

        "Nose down", "Nose up", "Nose left", "Nose right", "Roll left", "Roll right",
        "Throttle up", "Throttle down", "Full throttle", "Cut throttle",
        "Next step", "Autopilot", "Catch", "Divert or abort", "Switch vehicle",
        "Fewer engines", "More engines", "Flaps and fins", "Hold attitude", "Thrusters", "Vent",
        "Camera", "Map", "Faster time", "Slower time", "Warp to event", "Hide HUD", "Destroy (twice)",

    ];

    private readonly InputState _input;
    private readonly GlfwKey[] _keys = [.. Defaults];
    private readonly string[] _names = new string[Defaults.Length];

    public ActionMap(InputState input) {

        _input = input;

        for (var i = 0; i < _names.Length; i++) {

            _names[i] = NameOf(_keys[i]);

        }

    }

    public static int Count => Defaults.Length;

    public static string Label(GameAction action) => Labels[(int)action];

    public GlfwKey Key(GameAction action) => _keys[(int)action];

    // As printed on a key.
    public string KeyName(GameAction action) => _names[(int)action];

    public bool IsDefault(GameAction action) => _keys[(int)action] == Defaults[(int)action];

    public bool IsDown(GameAction action) => _input.IsDown(_keys[(int)action]);

    public bool WasPressed(GameAction action) => _input.WasPressed(_keys[(int)action]);

    public float Axis(GameAction negative, GameAction positive) => _input.Axis(_keys[(int)negative], _keys[(int)positive]);

    // Whatever used the key takes over the one this action gives up.
    public void Bind(GameAction action, GlfwKey key) {

        var held = Array.IndexOf(_keys, key);

        if (held >= 0) {

            Assign(held, _keys[(int)action]);

        }

        Assign((int)action, key);

    }

    public void Reset() {

        for (var i = 0; i < _keys.Length; i++) {

            Assign(i, Defaults[i]);

        }

    }

    private void Assign(int action, GlfwKey key) {

        _keys[action] = key;
        _names[action] = NameOf(key);

    }

    private static string NameOf(GlfwKey key) => key switch {

        GlfwKey.LeftShift or GlfwKey.RightShift => "Shift",
        GlfwKey.LeftControl or GlfwKey.RightControl => "Ctrl",
        GlfwKey.LeftAlt or GlfwKey.RightAlt => "Alt",
        GlfwKey.Backspace => "Bksp",
        GlfwKey.Minus => "−",
        GlfwKey.Equal => "=",
        GlfwKey.Period => ".",
        GlfwKey.Comma => ",",
        GlfwKey.Slash => "/",
        GlfwKey.Backslash => "\\",
        GlfwKey.Semicolon => ";",
        GlfwKey.Apostrophe => "'",
        GlfwKey.LeftBracket => "[",
        GlfwKey.RightBracket => "]",
        GlfwKey.GraveAccent => "`",
        _ when char.IsAsciiDigit((char)key) => ((char)key).ToString(),
        _ => key.ToString(),

    };

}
