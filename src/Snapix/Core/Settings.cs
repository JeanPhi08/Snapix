using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Snapix.Core
{
    public class AppSettings
    {
        public string HotkeyRegion { get; set; } = "PrintScreen";
        public string HotkeyFullscreen { get; set; } = "Shift+PrintScreen";
        public string HotkeyLastRegion { get; set; } = "Ctrl+PrintScreen";

        public bool StartWithWindows { get; set; } = true;
        public bool TakeOverPrintScreen { get; set; } = true;
        public bool CloseEditorAfterCopy { get; set; } = true;
        public bool ShowNotificationAfterCopy { get; set; } = false;
        public bool ShowMagnifier { get; set; } = true;
        public bool AutoUpdate { get; set; } = true;
        public bool EditorShowHistory { get; set; } = true;
        public int MaxHistory { get; set; } = 300;
        public string SaveFolder { get; set; } = "";

        // Last used editor options
        public string Color { get; set; } = "#FFE53935";
        public double Thickness { get; set; } = 4;
        public double FontSize { get; set; } = 24;
        public int TextStyle { get; set; } = 0;
        public bool Filled { get; set; } = false;
        public string Emoji { get; set; } = "😀";
        public double StickerSize { get; set; } = 0;          // 0 = automatic (based on font size)
        public string LastTool { get; set; } = "Rect";        // tool preselected when the editor opens
        public List<string> RecentEmojis { get; set; } = new(); // most recent first

        public int[] LastRegion { get; set; }
        public bool FirstRunDone { get; set; }

        // ---- persistence ----
        public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Snapix");
        private static string FilePath => Path.Combine(Folder, "settings.json");

        public static AppSettings Current { get; private set; } = new AppSettings();

        public string EffectiveSaveFolder
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(SaveFolder)) return SaveFolder;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Snapix");
            }
        }

        public static void Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath));
                    if (s != null) Current = s;
                }
            }
            catch
            {
                Current = new AppSettings();
            }
            if (Current.MaxHistory < 10) Current.MaxHistory = 10;
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }
    }
}
