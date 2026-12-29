using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Moonlight.Core;
using Windows.Data.Json;
using Windows.Storage;

namespace Moonlight.Input
{
    public enum PadPart { A, B, X, Y, LB, RB, LT, RT, L3, R3, Start, Back, Guide, DPad, LeftStick, RightStick, Gyro }

    // What a finger does when it lands between the buttons.
    public enum OpenArea { Nothing, Look, Mouse }

    public sealed class PadControl
    {
        public PadPart Part;
        public double X, Y;             // centre, 0 to 1 across the screen
        public double Size = 1;
        public bool Hidden;

        public PadControl Copy() { return new PadControl { Part = Part, X = X, Y = Y, Size = Size, Hidden = Hidden }; }
    }

    // One arrangement of the on-screen controller.
    public sealed class PadLayout
    {
        public string Name = "";
        public double Opacity = 0.65;
        public bool FloatingSticks = true;      // the stick centres itself under your thumb
        public bool AnalogTriggers;             // slide down a trigger to squeeze it
        public OpenArea OpenArea = OpenArea.Look;
        public List<PadControl> Controls = new List<PadControl>();

        public PadControl this[PadPart part] { get { return Controls.First(c => c.Part == part); } }

        public PadLayout Copy(string name)
        {
            return new PadLayout
            {
                Name = name, Opacity = Opacity, FloatingSticks = FloatingSticks, AnalogTriggers = AnalogTriggers, OpenArea = OpenArea,
                Controls = Controls.Select(c => c.Copy()).ToList()
            };
        }

        public JsonObject ToJson()
        {
            var controls = new JsonArray();
            foreach (var c in Controls)
            {
                var item = new JsonObject();
                item["part"] = JsonValue.CreateStringValue(c.Part.ToString());
                item["x"] = JsonValue.CreateNumberValue(c.X);
                item["y"] = JsonValue.CreateNumberValue(c.Y);
                item["size"] = JsonValue.CreateNumberValue(c.Size);
                item["hidden"] = JsonValue.CreateBooleanValue(c.Hidden);
                controls.Add(item);
            }
            var json = new JsonObject();
            json["name"] = JsonValue.CreateStringValue(Name);
            json["opacity"] = JsonValue.CreateNumberValue(Opacity);
            json["floating"] = JsonValue.CreateBooleanValue(FloatingSticks);
            json["analog"] = JsonValue.CreateBooleanValue(AnalogTriggers);
            json["open"] = JsonValue.CreateNumberValue((int)OpenArea);
            json["controls"] = controls;
            return json;
        }

        public static PadLayout FromJson(JsonObject json)
        {
            var layout = Layouts.Preset("full gamepad").Copy(json.GetNamedString("name", "layout"));
            layout.Opacity = json.GetNamedNumber("opacity", 0.65);
            layout.FloatingSticks = json.GetNamedBoolean("floating", true);
            layout.AnalogTriggers = json.GetNamedBoolean("analog", false);
            layout.OpenArea = (OpenArea)(int)json.GetNamedNumber("open", 1);
            foreach (var value in json.GetNamedArray("controls", new JsonArray()))
            {
                var item = value.GetObject();
                PadPart part;
                if (!Enum.TryParse(item.GetNamedString("part", ""), out part)) continue;
                var control = layout[part];
                control.X = item.GetNamedNumber("x", control.X);
                control.Y = item.GetNamedNumber("y", control.Y);
                control.Size = item.GetNamedNumber("size", 1);
                control.Hidden = item.GetNamedBoolean("hidden", false);
            }
            return layout;
        }
    }

    // The built-in layouts plus the user's own.
    public static class Layouts
    {
        private static Task loading;
        public static readonly List<PadLayout> Presets = MakePresets();
        public static readonly List<PadLayout> Custom = new List<PadLayout>();

        public static IEnumerable<PadLayout> All { get { return Presets.Concat(Custom); } }
        public static PadLayout Preset(string name) { return Presets.First(p => p.Name == name); }
        // Built fresh each time, so nothing that happened to the ones in use can affect it.
        public static PadLayout OriginalOf(string preset) { return MakePresets().First(p => p.Name == preset); }
        public static bool IsPreset(PadLayout layout) { return Presets.Contains(layout); }

        public static PadLayout For(string gameKey)
        {
            string name = Settings.LayoutFor(gameKey);
            return All.FirstOrDefault(l => l.Name == name) ?? All.FirstOrDefault(l => l.Name == Settings.DefaultLayout) ?? Presets[0];
        }

        public static string FreeName(string wanted)
        {
            string name = wanted;
            for (int i = 2; All.Any(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase)); i++) name = wanted + " " + i;
            return name;
        }

        public static Task LoadAsync() { return loading ?? (loading = LoadOnceAsync()); }

        private static async Task LoadOnceAsync()
        {
            var file = await ApplicationData.Current.LocalFolder.TryGetItemAsync("layouts.json") as StorageFile;
            JsonArray saved;
            if (file == null || !JsonArray.TryParse(await FileIO.ReadTextAsync(file), out saved)) return;
            foreach (var item in saved) Custom.Add(PadLayout.FromJson(item.GetObject()));
        }

        public static async Task SaveAsync()
        {
            var array = new JsonArray();
            foreach (var layout in Custom) array.Add(layout.ToJson());
            var folder = ApplicationData.Current.LocalFolder;
            var file = await folder.CreateFileAsync("layouts.new", CreationCollisionOption.ReplaceExisting);
            await FileIO.WriteTextAsync(file, array.Stringify());
            await file.RenameAsync("layouts.json", NameCollisionOption.ReplaceExisting);
        }

        private static List<PadLayout> MakePresets()
        {
            var full = new PadLayout { Name = "full gamepad" };
            Action<PadPart, double, double, double> put = (part, x, y, size) => full.Controls.Add(new PadControl { Part = part, X = x, Y = y, Size = size });
            put(PadPart.LT, .075, .115, 1); put(PadPart.LB, .195, .095, 1);
            put(PadPart.RT, .925, .115, 1); put(PadPart.RB, .805, .095, 1);
            put(PadPart.LeftStick, .135, .47, 1); put(PadPart.DPad, .275, .80, 1);
            put(PadPart.Y, .865, .32, 1); put(PadPart.X, .795, .45, 1); put(PadPart.B, .935, .45, 1); put(PadPart.A, .865, .58, 1);
            put(PadPart.RightStick, .715, .80, 1);
            put(PadPart.Back, .425, .075, 1); put(PadPart.Guide, .5, .075, 1); put(PadPart.Start, .575, .075, 1);
            put(PadPart.L3, .06, .84, 1); put(PadPart.R3, .94, .84, 1);
            put(PadPart.Gyro, .06, .66, 1);
            full[PadPart.Gyro].Hidden = true;

            var shooter = full.Copy("shooter");
            Move(shooter, PadPart.LT, .10, .30, 1.35); Move(shooter, PadPart.LB, .10, .10, 1);
            Move(shooter, PadPart.RT, .90, .30, 1.35); Move(shooter, PadPart.RB, .90, .10, 1);
            Move(shooter, PadPart.LeftStick, .16, .70, 1.1); Move(shooter, PadPart.DPad, .335, .83, .85);
            Move(shooter, PadPart.Y, .80, .52, .9); Move(shooter, PadPart.X, .74, .66, .9); Move(shooter, PadPart.B, .93, .60, .9); Move(shooter, PadPart.A, .87, .80, 1.15);
            Move(shooter, PadPart.L3, .04, .50, .9); Move(shooter, PadPart.R3, .70, .88, .9);
            shooter[PadPart.RightStick].Hidden = true;          // the right half of the screen is the look area instead

            var racing = full.Copy("racing");
            racing.AnalogTriggers = true;
            racing.OpenArea = OpenArea.Nothing;
            Move(racing, PadPart.LT, .74, .66, 1.9); Move(racing, PadPart.RT, .91, .60, 2.1);
            Move(racing, PadPart.LB, .10, .13, 1); Move(racing, PadPart.RB, .22, .13, 1);
            Move(racing, PadPart.LeftStick, .16, .64, 1.35);
            Move(racing, PadPart.X, .70, .13, .9); Move(racing, PadPart.Y, .78, .13, .9); Move(racing, PadPart.A, .86, .13, .9); Move(racing, PadPart.B, .94, .13, .9);
            Move(racing, PadPart.DPad, .39, .82, .8);
            foreach (var part in new[] { PadPart.RightStick, PadPart.L3, PadPart.R3 }) racing[part].Hidden = true;

            var platformer = full.Copy("platformer");
            platformer.OpenArea = OpenArea.Nothing;
            Move(platformer, PadPart.DPad, .16, .68, 1.5);
            Move(platformer, PadPart.A, .84, .82, 1.4); Move(platformer, PadPart.B, .94, .60, 1.25); Move(platformer, PadPart.X, .73, .62, 1.25); Move(platformer, PadPart.Y, .84, .42, 1.1);
            foreach (var part in new[] { PadPart.LeftStick, PadPart.RightStick, PadPart.L3, PadPart.R3 }) platformer[part].Hidden = true;

            return new List<PadLayout> { full, shooter, racing, platformer };
        }

        private static void Move(PadLayout layout, PadPart part, double x, double y, double size)
        {
            var control = layout[part];
            control.X = x; control.Y = y; control.Size = size;
        }
    }
}
