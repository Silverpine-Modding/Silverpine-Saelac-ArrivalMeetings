using BepInEx.Configuration;
using Silverpine.ModdingTools;
using UnityEngine;

namespace ArrivalMeetings;

public sealed class SettingsWindow : ModToolBehaviour
{
    private const float DesignWidth = 1920f;
    private const float DesignHeight = 1080f;
    private const float WindowWidth = 1000f;
    private const float WindowHeight = 850f;
    private const float ScreenMargin = 24f;

    private Rect window;
    private Vector2 scroll;
    private int duration;
    private GUIStyle? windowStyle, labelStyle, noteStyle, toggleStyle, buttonStyle;

    internal static void Open(ModToolSession session)
    {
        var root = new GameObject("Arrival Meetings Settings");
        var view = root.AddComponent<SettingsWindow>();
        view.AttachSession(session);
        view.duration = Plugin.StayTurns.Value;
        view.window = new Rect((DesignWidth - WindowWidth) / 2f, (DesignHeight - WindowHeight) / 2f,
            WindowWidth, WindowHeight);
    }

    private void OnGUI()
    {
        if (FrameworkSession == null || FrameworkSession.IsClosed || Screen.width <= 0 || Screen.height <= 0)
            return;

        // Use the same aspect-preserving framework coordinates as the other mod settings screens.
        // BeginScaled recalculates on every draw, including resolution/fullscreen changes while open.
        using ModGuiScope scope = ModGui.BeginScaled(DesignWidth, DesignHeight);
        GUI.enabled = true;
        GUI.depth = -1000;
        GUI.color = Color.white;
        GUI.contentColor = Color.white;
        EnsureStyles();

        // Cover the actual screen, including the margins outside the design area on ultrawide displays.
        Matrix4x4 scaledMatrix = GUI.matrix;
        GUI.matrix = Matrix4x4.identity;
        GUI.color = new Color(0.025f, 0.035f, 0.05f, 0.98f);
        GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
        GUI.matrix = scaledMatrix;
        GUI.color = Color.white;

        ClampWindow();
        GUI.backgroundColor = new Color(0.035f, 0.045f, 0.06f, 1f);
        window = GUILayout.Window(GetInstanceID(), window, Draw, "Arrival Meetings", windowStyle!,
            GUILayout.Width(WindowWidth), GUILayout.Height(WindowHeight));
        ClampWindow();
    }

    private void ClampWindow()
    {
        window.x = Mathf.Clamp(window.x, ScreenMargin, DesignWidth - window.width - ScreenMargin);
        window.y = Mathf.Clamp(window.y, ScreenMargin, DesignHeight - window.height - ScreenMargin);
    }

    private void EnsureStyles()
    {
        if (windowStyle != null) return;
        windowStyle = new GUIStyle(GUI.skin.window)
        {
            fontSize = 30,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.UpperCenter,
            padding = new RectOffset(32, 32, 64, 28)
        };
        // A solid texture avoids the translucent stock window, including when another control has focus.
        foreach (GUIStyleState state in new[] { windowStyle.normal, windowStyle.hover, windowStyle.active,
            windowStyle.focused, windowStyle.onNormal, windowStyle.onHover, windowStyle.onActive, windowStyle.onFocused })
        {
            state.background = Texture2D.whiteTexture;
            state.textColor = Color.white;
        }
        labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 24, wordWrap = true };
        noteStyle = new GUIStyle(labelStyle) { fontSize = 22 };
        noteStyle.normal.textColor = new Color(0.8f, 0.85f, 0.91f);
        toggleStyle = new GUIStyle(GUI.skin.toggle) { fontSize = 24, wordWrap = true };
        buttonStyle = new GUIStyle(GUI.skin.button) { fontSize = 24 };
        labelStyle.normal.textColor = Color.white;
    }

    private void Toggle(ConfigEntry<bool> setting, string label)
    {
        bool value = GUILayout.Toggle(setting.Value, label, toggleStyle!, GUILayout.MinHeight(56));
        if (value != setting.Value) setting.Value = value;
    }

    private void Stepper(ConfigEntry<int> setting, string label, int min, int max)
    {
        GUILayout.BeginHorizontal();
        GUILayout.Label(label + setting.Value, labelStyle!);
        if (GUILayout.Button("−", buttonStyle!, GUILayout.Width(64), GUILayout.Height(48)) && setting.Value > min) setting.Value--;
        if (GUILayout.Button("+", buttonStyle!, GUILayout.Width(64), GUILayout.Height(48)) && setting.Value < max) setting.Value++;
        GUILayout.EndHorizontal();
    }

    private void Draw(int id)
    {
        // Restore the ordinary control tint inside the dark window.
        GUI.backgroundColor = Color.white;
        scroll = GUILayout.BeginScrollView(scroll, GUILayout.ExpandHeight(true));
        GUILayout.Label("When a dialogue game action moves you to another room, intended meeting targets can join the conversation.",
            labelStyle!);
        GUILayout.Space(20);
        Toggle(Plugin.EnabledSetting, "Enable travel, participants and arrival meetings");
        Toggle(Plugin.Automatic, "Automatically add targets confirmed by the dialogue model");
        Toggle(Plugin.BringAbsent, "Bring intended NPCs from elsewhere in the loaded world");
        GUILayout.Space(18);
        Stepper(Plugin.MaxGuests, "Guests per arrival: ", 1, 8);
        Stepper(Plugin.HistoryLength, "Recent dialogue entries for intent checks: ", 4, 30);
        GUILayout.Space(18);
        GUILayout.Label("Meeting routine duration: " + duration + " turns", labelStyle!);
        duration = Mathf.RoundToInt(GUILayout.HorizontalSlider(duration, 1, 120, GUILayout.Height(30)));
        // BepInEx writes the config file synchronously. Save once after the drag.
        if (GUIUtility.hotControl == 0 && Plugin.StayTurns.Value != duration) Plugin.StayTurns.Value = duration;
        GUILayout.Space(20);
        GUILayout.Label("Choose Participants to invite nearby NPCs or let someone leave. Travel lets you choose a property, room and optional guests. Use Meet on arrival to add more guests after you arrive.",
            noteStyle!);
        GUILayout.Space(16);
        GUILayout.Label(MeetingController.LastStatus, noteStyle!);
        GUILayout.EndScrollView();
        GUILayout.Space(16);
        if (GUILayout.Button("Close", buttonStyle!, GUILayout.Height(52)))
        {
            ReleaseSession();
            Destroy(gameObject);
        }
        GUI.DragWindow(new Rect(0, 0, window.width, 54));
    }
}
