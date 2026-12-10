using System.Text.Json;
using System.Text.Json.Nodes;

namespace Golem.Sync;

public static class PortControlsTranslator
{
    public static readonly IReadOnlyList<string> KbmOptions =
    [
        "Unbound",
        "Mouse Left", "Mouse Right", "Mouse Middle",
        "W", "A", "S", "D",
        "E", "F", "Q", "R", "T", "G", "C", "V", "Z", "X",
        "I", "J", "K", "L", "M",
        "Space", "Left Shift", "Left Ctrl", "Tab", "Enter", "Escape", "Backspace",
        "Up", "Down", "Left", "Right",
        "1", "2", "3", "4", "F5", "F9"
    ];

    public static readonly IReadOnlyList<string> ControllerOptions =
    [
        "Unbound",
        "A", "B", "X", "Y",
        "LB", "RB", "LT", "RT",
        "LS Click", "RS Click",
        "Start", "Back / View",
        "D-Pad Up", "D-Pad Down", "D-Pad Left", "D-Pad Right",
        "Left Stick Up", "Left Stick Down", "Left Stick Left", "Left Stick Right",
        "Right Stick Up", "Right Stick Down", "Right Stick Left", "Right Stick Right"
    ];

    public static GameControlsConfig BuildDefaultConfig(string gameId, string platform)
    {
        string plat = (platform ?? "").Trim().ToLowerInvariant();
        List<ControlBindingEntry> raw = plat switch
        {
            "n64" => BuildN64Defaults(),
            "ps2" => BuildPs2Defaults(),
            "ps1" => BuildPs1Defaults(),
            _ => BuildPcDefaults()
        };

        return new GameControlsConfig
        {
            GameId = gameId,
            Platform = plat,
            Customized = false,
            Bindings = raw.OrderBy(b => b.DisplayName, StringComparer.OrdinalIgnoreCase).ToList(),
            UpdatedUtc = DateTime.UtcNow.ToString("O")
        };
    }

    public static GameControlsConfig NormalizeSorted(GameControlsConfig config)
    {
        GameControlsConfig defaults = BuildDefaultConfig(config.GameId, config.Platform);
        var byId = config.Bindings.ToDictionary(b => b.ActionId, StringComparer.OrdinalIgnoreCase);

        var merged = new List<ControlBindingEntry>();
        foreach (ControlBindingEntry def in defaults.Bindings)
        {
            if (byId.TryGetValue(def.ActionId, out ControlBindingEntry? existing))
            {
                existing.DisplayName = def.DisplayName;
                existing.DefaultKbm = def.DefaultKbm;
                existing.DefaultController = def.DefaultController;
                if (string.IsNullOrWhiteSpace(existing.KbmBinding)) existing.KbmBinding = def.DefaultKbm;
                if (string.IsNullOrWhiteSpace(existing.ControllerBinding)) existing.ControllerBinding = def.DefaultController;
                merged.Add(existing);
            }
            else
            {
                merged.Add(def);
            }
        }

        config.Bindings = merged.OrderBy(b => b.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        return config;
    }

    public static void ApplyControlsToSettingsJson(string settingsJsonPath, GameControlsConfig config)
    {
        string? dir = Path.GetDirectoryName(settingsJsonPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        JsonObject root;
        if (File.Exists(settingsJsonPath))
        {
            try
            {
                root = JsonNode.Parse(File.ReadAllText(settingsJsonPath)) as JsonObject ?? new JsonObject();
            }
            catch
            {
                root = new JsonObject();
            }
        }
        else
        {
            root = new JsonObject();
        }

        if (root["controls"] is not JsonObject controlsObj)
        {
            controlsObj = new JsonObject();
            root["controls"] = controlsObj;
        }

        string plat = (config.Platform ?? "").Trim().ToLowerInvariant();
        if (plat == "ps2")
        {
            controlsObj["layout"] = "ps2";
            if (controlsObj["bindings"] is not JsonObject bindingsObj)
            {
                bindingsObj = new JsonObject();
                controlsObj["bindings"] = bindingsObj;
            }
            var ps2Obj = new JsonObject();
            foreach (ControlBindingEntry b in config.Bindings)
            {
                var arr = new JsonArray();
                string? kbmTok = ToPs2Token(b.KbmBinding);
                string? padTok = ToPs2Token(b.ControllerBinding);
                if (!string.IsNullOrEmpty(kbmTok)) arr.Add(kbmTok);
                if (!string.IsNullOrEmpty(padTok)) arr.Add(padTok);
                ps2Obj[b.ActionId] = arr;
            }
            bindingsObj["ps2"] = ps2Obj;
        }
        else if (plat == "n64")
        {
            if (config.Customized)
            {
                controlsObj["profile"] = "Custom";
            }
            var customArr = new JsonArray();
            foreach (ControlBindingEntry b in config.Bindings)
            {
                JsonObject? entry = ToN64CustomEntry(b.DisplayName, b.ControllerBinding, b.KbmBinding);
                if (entry is not null)
                {
                    customArr.Add(entry);
                }
            }
            controlsObj["custom_bindings"] = customArr;
        }

        var gpMap = new JsonObject();
        foreach (ControlBindingEntry b in config.Bindings)
        {
            gpMap[b.ActionId] = new JsonObject
            {
                ["name"] = b.DisplayName,
                ["kbm"] = b.KbmBinding,
                ["controller"] = b.ControllerBinding
            };
        }
        controlsObj["golem_play_bindings"] = gpMap;

        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            root.WriteTo(writer);
        }
        File.WriteAllBytes(settingsJsonPath, ms.ToArray());
    }

    private static List<ControlBindingEntry> BuildN64Defaults() =>
    [
        Entry("a_button", "A Button", "F", "A"),
        Entry("analog_down", "Analog Stick Down", "S", "Left Stick Down"),
        Entry("analog_left", "Analog Stick Left", "A", "Left Stick Left"),
        Entry("analog_right", "Analog Stick Right", "D", "Left Stick Right"),
        Entry("analog_up", "Analog Stick Up", "W", "Left Stick Up"),
        Entry("b_button", "B Button", "R", "X"),
        Entry("c_down", "C-Down", "Down", "Right Stick Down"),
        Entry("c_left", "C-Left", "Left", "Right Stick Left"),
        Entry("c_right", "C-Right", "Right", "Right Stick Right"),
        Entry("c_up", "C-Up", "Up", "Right Stick Up"),
        Entry("dpad_down", "D-Pad Down", "K", "D-Pad Down"),
        Entry("dpad_left", "D-Pad Left", "J", "D-Pad Left"),
        Entry("dpad_right", "D-Pad Right", "L", "D-Pad Right"),
        Entry("dpad_up", "D-Pad Up", "I", "D-Pad Up"),
        Entry("l_shoulder", "L Shoulder", "Tab", "Back / View"),
        Entry("r_shoulder", "R Shoulder", "Mouse Right", "RT"),
        Entry("start", "Start", "Enter", "Start"),
        Entry("z_trigger", "Z Trigger", "Mouse Left", "LT")
    ];

    private static List<ControlBindingEntry> BuildPs2Defaults() =>
    [
        Entry("circle", "Circle", "Tab", "B"),
        Entry("cross", "Cross", "F", "A"),
        Entry("down", "D-Pad Down", "S", "D-Pad Down"),
        Entry("left", "D-Pad Left", "Left", "D-Pad Left"),
        Entry("right", "D-Pad Right", "Right", "D-Pad Right"),
        Entry("up", "D-Pad Up", "W", "D-Pad Up"),
        Entry("dodge", "Dodge", "Space", "LS Click"),
        Entry("guard", "Guard", "Mouse Middle", "LT"),
        Entry("l1", "L1", "A", "LB"),
        Entry("l2", "L2", "K", "LT"),
        Entry("l3", "L3", "Unbound", "LS Click"),
        Entry("r1", "R1", "D", "RB"),
        Entry("r2", "R2", "I", "RT"),
        Entry("r3", "R3", "Unbound", "RS Click"),
        Entry("run", "Run", "Left Shift", "Unbound"),
        Entry("select", "Select", "Backspace", "Back / View"),
        Entry("square", "Square", "Mouse Left", "X"),
        Entry("start", "Start", "Escape", "Start"),
        Entry("triangle", "Triangle", "Q", "Y")
    ];

    private static List<ControlBindingEntry> BuildPs1Defaults() =>
    [
        Entry("circle", "Circle", "Tab", "B"),
        Entry("cross", "Cross", "F", "A"),
        Entry("dpad_down", "D-Pad Down", "S", "D-Pad Down"),
        Entry("dpad_left", "D-Pad Left", "A", "D-Pad Left"),
        Entry("dpad_right", "D-Pad Right", "D", "D-Pad Right"),
        Entry("dpad_up", "D-Pad Up", "W", "D-Pad Up"),
        Entry("l1", "L1", "Q", "LB"),
        Entry("l2", "L2", "1", "LT"),
        Entry("r1", "R1", "E", "RB"),
        Entry("r2", "R2", "2", "RT"),
        Entry("select", "Select", "Backspace", "Back / View"),
        Entry("square", "Square", "Mouse Left", "X"),
        Entry("start", "Start", "Escape", "Start"),
        Entry("triangle", "Triangle", "R", "Y")
    ];

    private static List<ControlBindingEntry> BuildPcDefaults() =>
    [
        Entry("action", "Action / Use", "E", "X"),
        Entry("alt_fire", "Aim / Alt Fire", "Mouse Right", "LT"),
        Entry("crouch", "Crouch", "Left Ctrl", "B"),
        Entry("fire", "Fire / Attack", "Mouse Left", "RT"),
        Entry("inventory", "Inventory", "Tab", "Back / View"),
        Entry("jump", "Jump", "Space", "A"),
        Entry("map", "Map", "M", "Y"),
        Entry("move_back", "Move Backward", "S", "Left Stick Down"),
        Entry("move_fwd", "Move Forward", "W", "Left Stick Up"),
        Entry("move_left", "Move Left", "A", "Left Stick Left"),
        Entry("move_right", "Move Right", "D", "Left Stick Right"),
        Entry("pause", "Pause / Menu", "Escape", "Start"),
        Entry("reload", "Reload", "R", "LB"),
        Entry("sprint", "Sprint", "Left Shift", "LS Click")
    ];

    private static ControlBindingEntry Entry(string id, string name, string defKbm, string defCtrl) => new()
    {
        ActionId = id,
        DisplayName = name,
        KbmBinding = defKbm,
        ControllerBinding = defCtrl,
        DefaultKbm = defKbm,
        DefaultController = defCtrl
    };

    private static string? ToPs2Token(string binding)
    {
        if (string.IsNullOrWhiteSpace(binding) || binding.Equals("Unbound", StringComparison.OrdinalIgnoreCase))
            return null;

        return binding switch
        {
            "Mouse Left" => "mouse:left",
            "Mouse Right" => "mouse:right",
            "Mouse Middle" => "mouse:middle",
            "A" => "pad:a",
            "B" => "pad:b",
            "X" => "pad:x",
            "Y" => "pad:y",
            "LB" => "pad:leftshoulder",
            "RB" => "pad:rightshoulder",
            "LT" => "trigger:left",
            "RT" => "trigger:right",
            "LS Click" => "pad:leftstick",
            "RS Click" => "pad:rightstick",
            "Start" => "pad:start",
            "Back / View" => "pad:back",
            "D-Pad Up" => "pad:dpup",
            "D-Pad Down" => "pad:dpdown",
            "D-Pad Left" => "pad:dpleft",
            "D-Pad Right" => "pad:dpright",
            "Left Shift" => "key:Left Shift",
            "Left Ctrl" => "key:Left Ctrl",
            _ => $"key:{binding}"
        };
    }

    private static JsonObject? ToN64CustomEntry(string actionName, string controllerBinding, string kbmBinding)
    {
        // Prefer controller binding for gc_button/gc_axis in custom_bindings; fall back to key/mouse if controller is Unbound
        if (!string.IsNullOrWhiteSpace(controllerBinding) && !controllerBinding.Equals("Unbound", StringComparison.OrdinalIgnoreCase))
        {
            (string type, int index, int dir)? mapped = controllerBinding switch
            {
                "A" => ("gc_button", 0, 0),
                "B" => ("gc_button", 1, 0),
                "X" => ("gc_button", 2, 0),
                "Y" => ("gc_button", 3, 0),
                "Back / View" => ("gc_button", 4, 0),
                "Start" => ("gc_button", 6, 0),
                "LS Click" => ("gc_button", 7, 0),
                "RS Click" => ("gc_button", 8, 0),
                "LB" => ("gc_button", 9, 0),
                "RB" => ("gc_button", 10, 0),
                "D-Pad Up" => ("gc_button", 11, 0),
                "D-Pad Down" => ("gc_button", 12, 0),
                "D-Pad Left" => ("gc_button", 13, 0),
                "D-Pad Right" => ("gc_button", 14, 0),
                "Left Stick Left" => ("gc_axis", 0, -1),
                "Left Stick Right" => ("gc_axis", 0, 1),
                "Left Stick Up" => ("gc_axis", 1, -1),
                "Left Stick Down" => ("gc_axis", 1, 1),
                "Right Stick Left" => ("gc_axis", 2, -1),
                "Right Stick Right" => ("gc_axis", 2, 1),
                "Right Stick Up" => ("gc_axis", 3, -1),
                "Right Stick Down" => ("gc_axis", 3, 1),
                "LT" => ("gc_axis", 4, 1),
                "RT" => ("gc_axis", 5, 1),
                _ => null
            };
            if (mapped is not null)
            {
                return new JsonObject
                {
                    ["action"] = actionName,
                    ["type"] = mapped.Value.type,
                    ["index"] = mapped.Value.index,
                    ["dir"] = mapped.Value.dir
                };
            }
        }

        if (!string.IsNullOrWhiteSpace(kbmBinding) && !kbmBinding.Equals("Unbound", StringComparison.OrdinalIgnoreCase))
        {
            int scancode = ToSdlScancode(kbmBinding);
            if (scancode > 0)
            {
                return new JsonObject
                {
                    ["action"] = actionName,
                    ["type"] = "key",
                    ["index"] = scancode,
                    ["dir"] = 0
                };
            }
            int mouseBtn = kbmBinding switch
            {
                "Mouse Left" => 1,
                "Mouse Middle" => 2,
                "Mouse Right" => 3,
                _ => 0
            };
            if (mouseBtn > 0)
            {
                return new JsonObject
                {
                    ["action"] = actionName,
                    ["type"] = "mouse",
                    ["index"] = mouseBtn,
                    ["dir"] = 0
                };
            }
        }

        return null;
    }

    private static int ToSdlScancode(string key) => key switch
    {
        "A" => 4, "B" => 5, "C" => 6, "D" => 7, "E" => 8, "F" => 9, "G" => 10,
        "H" => 11, "I" => 12, "J" => 13, "K" => 14, "L" => 15, "M" => 16,
        "N" => 17, "O" => 18, "P" => 19, "Q" => 20, "R" => 21, "S" => 22,
        "T" => 23, "U" => 24, "V" => 25, "W" => 26, "X" => 27, "Y" => 28, "Z" => 29,
        "1" => 30, "2" => 31, "3" => 32, "4" => 33,
        "Enter" => 40, "Escape" => 41, "Backspace" => 42, "Tab" => 43, "Space" => 44,
        "F5" => 62, "F9" => 66,
        "Right" => 79, "Left" => 80, "Down" => 81, "Up" => 82,
        "Left Ctrl" => 224, "Left Shift" => 225,
        _ => 0
    };
}
