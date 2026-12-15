using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using System.Threading.Tasks;
using UnityEngine;

namespace ArrivalMeetings;

// One controlled speaking turn per entering/departing NPC, with Continue between speakers.
// Use the game's dialogue generator and native NPC display. Only turn scheduling
// belongs to this exchange; Continue must finish the line before removing its speaker.
internal sealed class ParticipantExchange
{
    private static ParticipantExchange? active;
    internal static bool Busy => active != null;
    internal static bool CanMutate => active?.Valid == true;
    internal static List<NeuralNPC> SelectedNearby => active?.nearby ?? new();
    private readonly DialogBox box = DialogBox.Instance;
    private readonly Player player = Player.Instance;
    private readonly SaveUI save = SaveUI.Instance;
    private readonly Vector2Int origin = Player.Instance.transform.GetVector2IntPosition();
    private readonly List<NeuralNPC> nearby, desired;
    private List<NeuralNPC> expected;
    private int revision = MeetingController.ConversationRevision;
    private readonly TaskCompletionSource<bool> canceled = new();
    private bool saveBlocked;
    private TaskCompletionSource<bool>? rendering, waitingForContinue;
    private Action? removeCue;
    private int turn;
    private bool continuing, lineReady;
    private string draft = "";
    private NeuralNPC? lastSpeaker;

    private ParticipantExchange(List<NeuralNPC> original, List<NeuralNPC> selection, List<NeuralNPC> candidates)
    { expected = original; desired = selection; nearby = candidates; }

    private bool SameConversation => !SerializationManager.loadingSave && box != null && box == DialogBox.Instance &&
        box.isOpen && !box.endDialogQueued && player != null && player == Player.Instance &&
        save == SaveUI.Instance && revision == MeetingController.ConversationRevision;

    private bool Valid => active == this && SameConversation && Plugin.EnabledSetting.Value && !player.inCombat &&
        player.transform.GetVector2IntPosition() == origin && RosterMatches();

    // This check also runs while a model request is pending. Don't allocate a roster every frame.
    private bool RosterMatches()
    {
        var group = NeuralNPC.multiDialogParticipants;
        if (group == null) return expected.Count == 1 && expected[0] != null && expected[0] == NeuralNPC.currentActiveDialogNeuralNPC;
        if (group.Count != expected.Count || !group.Contains(NeuralNPC.currentActiveDialogNeuralNPC)) return false;
        for (int i = 0; i < group.Count; i++) if (group[i] == null || group[i] != expected[i]) return false;
        return true;
    }

    internal static void CheckState()
    {
        if (active != null && !active.Valid) Cancel(restore: true);
    }

    internal static async Task Start(IReadOnlyList<NeuralNPC> original, IEnumerable<NeuralNPC> selection)
    {
        if (!ParticipantController.CanEdit || !original.SequenceEqual(MeetingController.Participants()))
        { MeetingController.Notify("The conversation changed. Open Participants again."); return; }
        var desired = selection.Distinct().ToList();
        if (desired.Count == original.Count && desired.All(original.Contains)) return;
        var nearby = desired.Any(n => !original.Contains(n)) ? ParticipantController.Nearby() : new List<NeuralNPC>();
        if (desired.Except(original).Any(n => !nearby.Contains(n)))
        { MeetingController.Notify("A selected NPC is no longer nearby and visible."); return; }
        var exchange = new ParticipantExchange(original.ToList(), desired, nearby);
        active = exchange;
        await exchange.Run();
    }

    private void AcceptChanges()
    { revision = MeetingController.ConversationRevision; expected = MeetingController.Participants(); }

    private async Task Run()
    {
        string finalText = "The conversation continues.";
        try
        {
            save.SetSaveBlock(true); saveBlocked = true;
            var input = MeetingPicker.InputField(box);
            if (input != null) { draft = input.text; input.text = ""; }
            box.SetTalkAllowedState(false);
            List<NeuralNPC> removals = expected.Except(desired).ToList();
            List<NeuralNPC> additions = desired.Except(expected).ToList();
            if (additions.Count > 0)
            {
                if (!ParticipantController.Apply(expected, expected.Concat(additions), out finalText, exchange: true)) return;
                AcceptChanges();
                if (additions.Any(n => !expected.Contains(n))) { removals.Clear(); MeetingController.Notify(finalText); }
                foreach (NeuralNPC npc in additions.Where(expected.Contains))
                    if (!await Say(npc, farewell: false)) return;
            }
            foreach (NeuralNPC npc in removals)
            {
                if (!Valid || !MeetingController.EligibleCharacter(npc)) return;
                if (!await Say(npc, farewell: true)) return;
                if (expected.Count == 1) box.SetTalkAllowedState(true);
                if (!ParticipantController.Apply(expected, expected.Where(n => n != npc).ToList(), out finalText, exchange: true)) return;
                if (!box.isOpen) return;
                AcceptChanges();
            }
        }
        catch (Exception ex)
        {
            finalText = "Participant changes stopped after an error. The current conversation is still available.";
            Plugin.Log.LogWarning("Participant greetings/farewells failed: " + ex);
        }
        finally
        {
            if (active == this) Finish(true, finalText);
        }
    }

    private async Task<bool> Say(NeuralNPC npc, bool farewell)
    {
        if (!Valid) return false;
        NeuralNPC.currentActiveDialogNeuralNPC = npc;
        int currentTurn = ++turn;
        lineReady = false;
        string kind = farewell ? "farewell" : "greeting";
        box.DisplayTextNoDialog("Generating " + npc.GetFinalName() + "'s " + kind + "...",
            new DialogOption("Cancel remaining changes", () =>
            {
                if (active == this && currentTurn == turn && waitingForContinue == null) Cancel(restore: true);
            }, endDialog: false));
        string roster = NeuralNPC.ToAnd(expected.Select(n => n.GetFinalName()).Prepend(player.playerName).ToList());
        string instruction = "Present participants: " + roster + ". " +
            (farewell ? "You are leaving this conversation now. Give a brief, in-character farewell before stepping out of the discussion. " :
                "You have just joined this conversation. Give a brief, in-character greeting or entrance. You did not hear discussion while you were absent. ") +
            "Write only " + npc.GetFinalName() + "'s spoken line and optional brief action, at most two sentences. " +
            "Do not speak for others, start new activities, request game actions, or move the group to another location.";
        string text;
        bool generated = false;
        string historyText = "";
        var history = npc.dialogElements;
        var cue = history.AddToDialog(SpeakerType.System, instruction);
        removeCue = () => history.Remove(cue);
        try
        {
            // Generate is the same awaitable dialogue path used by GenerateDialog /
            // GenerateMultiDialog, including model settings, memory and character context.
            Task<string> request = (Task<string>)AccessTools.Method(typeof(NeuralNPC), "Generate")
                .Invoke(npc, new object[] { false })!;
            // Observe a late request failure even when its scene was canceled while awaiting the model.
            _ = request.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            if (await Task.WhenAny(request, canceled.Task) != request || !Valid) return false;
            text = await request;
            text = (string)AccessTools.Method(typeof(NeuralNPC), "RemoveToolTags").Invoke(null, new object[] { text })!;
            if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("The dialogue model returned an empty line.");
            historyText = (string)AccessTools.Method(typeof(NeuralNPC), "TransformTextForGenerateDialog").Invoke(npc, new object[] { text })!;
            string name = npc.GetFinalName();
            if (string.IsNullOrWhiteSpace(historyText) || historyText.Trim() == name + ":")
                throw new InvalidOperationException("No speech remained after dialogue formatting.");
            text = historyText;
            string translation = "";
            if (SettingsUI.Instance.GetDialogLanguage() != Language.English)
            {
                try
                {
                    string context = history.LastOrDefault(d => d.speakerType == SpeakerType.Player || d.speakerType == SpeakerType.NPC)?.GetNamedContents() ?? "";
                    string line = text.StartsWith(name + ": ", StringComparison.Ordinal) ? text.Substring(name.Length + 2) : text;
                    Task<string> translating = InferenceServerSetupHandler.Instance.Translate(context, name, line, SettingsUI.Instance.GetDialogLanguage());
                    _ = translating.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                    if (await Task.WhenAny(translating, canceled.Task) != translating || !Valid) return false;
                    string translated = await translating;
                    if (!string.IsNullOrWhiteSpace(translated)) text = translation = name + ": " + translated;
                }
                catch (Exception ex) { Plugin.Log.LogWarning("Showing the original dialogue after translation failed: " + ex); }
            }
            if (!Valid) return false;
            AccessTools.Field(typeof(NeuralNPC), "lastTranslation").SetValue(npc, translation);
            generated = true;
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning("Could not generate " + npc.GetFinalName() + "'s " + kind + ": " + ex);
            text = "A " + kind + " could not be generated for " + npc.GetFinalName() + ". Continue to complete the participant change.";
        }
        finally { ClearCue(); }
        if (!Valid) return false;
        if (generated)
            foreach (var listenerHistory in expected.Select(n => n.dialogElements).Distinct()) listenerHistory.AddToDialog(SpeakerType.NPC, historyText);
        var continued = new TaskCompletionSource<bool>();
        waitingForContinue = rendering = continued;
        lastSpeaker = npc;
        try
        {
            AccessTools.Method(typeof(NeuralNPC), "DisplayMultiDialogText").Invoke(null, new object?[] { npc, null, text });
        }
        finally { rendering = null; }
        await Task.WhenAny(continued.Task, canceled.Task);
        if (waitingForContinue == continued) waitingForContinue = null;
        if (!Valid || !continued.Task.IsCompleted) return false;
        StopContinuing();
        return true;
    }

    // Modify just our native DisplayText call. Other dialogue retains its own callbacks.
    internal static void ConfigureDisplay(DialogBox box, ref Action<string> input, ref Action? finished)
    {
        var exchange = active;
        var continued = exchange?.rendering;
        if (exchange == null || exchange.box != box) return;
        if (continued == null) { Cancel(); return; } // Another native turn took over.
        input = _ =>
        {
            if (active != exchange || exchange.waitingForContinue != continued || box.isAnimatingText || continued.Task.IsCompleted) return;
            if (!exchange.Valid) { Cancel(restore: true); return; }
            box.SetTalkAllowedState(false);
            continued.TrySetResult(true);
        };
        finished = () =>
        {
            if (active != exchange || exchange.waitingForContinue != continued) return;
            if (!exchange.Valid) { Cancel(restore: true); return; }
            exchange.lineReady = exchange.continuing = true;
            box.StartContinueOnlyMode();
            box.SetTalkAllowedState(true);
        };
    }

    // Native SendInput would process a draft, charge for payments, and record player input.
    internal static bool HandleInput(DialogBox box)
    {
        var exchange = active;
        if (exchange == null || exchange.box != box) return false;
        if (!exchange.Valid) Cancel(restore: true);
        else if (exchange.continuing && !box.isAnimatingText && exchange.waitingForContinue is { } next && !next.Task.IsCompleted)
        {
            box.SetTalkAllowedState(false);
            next.TrySetResult(true);
        }
        return true;
    }

    private void StopContinuing()
    {
        if (!continuing) return;
        continuing = false;
        box.StopContinueOnlyMode();
    }

    internal static void OnInterrupt()
    {
        if (active?.continuing != true) return;
        active.continuing = false;
        Cancel(restore: true);
    }

    private void ClearCue()
    {
        removeCue?.Invoke();
        removeCue = null;
    }

    private void Finish(bool restore, string message)
    {
        bool same = SameConversation;
        active = null;
        ClearCue();
        if (saveBlocked && save != null) save.SetSaveBlock(false);
        canceled.TrySetResult(true);
        if (!same) return;
        try
        {
            StopContinuing();
            if (!restore || NeuralNPC.currentActiveDialogNeuralNPC == null) return;
            if (lineReady && lastSpeaker == NeuralNPC.currentActiveDialogNeuralNPC && NeuralNPC.multiDialogParticipants != null && !box.isAnimatingText)
                MeetingPicker.Redraw(box, removeInterrupt: true);
            else ParticipantController.Refresh(message);
        }
        finally
        {
            if (restore && !NeuralNPC.npcFunctionsBeingInvoked && save != null && !save.IsSavingBlocked()) box.SetTalkAllowedState(true);
            var input = MeetingPicker.InputField(box);
            if (input != null && input.text.Length == 0) input.text = draft;
        }
    }

    internal static void Cancel(bool restore = false) =>
        active?.Finish(restore, "Remaining participant changes canceled. The conversation continues.");
}

[HarmonyPatch(typeof(DialogBox), "Update")]
internal static class ParticipantStatePatch
{
    private static void Postfix() => ParticipantExchange.CheckState();
}

[HarmonyPatch(typeof(DialogBox), nameof(DialogBox.SendInput))]
internal static class ParticipantContinuePatch
{
    private static bool Prefix(DialogBox __instance) => !ParticipantExchange.HandleInput(__instance);
}

[HarmonyPatch(typeof(DialogBox), nameof(DialogBox.DisplayText))]
internal static class ParticipantSpeechDisplayPatch
{
    private static void Prefix(DialogBox __instance, ref Action<string> inputCallback, ref Action? finishedAnimatingCallback) =>
        ParticipantExchange.ConfigureDisplay(__instance, ref inputCallback, ref finishedAnimatingCallback);
}

[HarmonyPatch(typeof(DialogBox), nameof(DialogBox.StopContinueOnlyMode))]
internal static class ParticipantSpeechInterruptPatch
{
    private static void Postfix()
    {
        MeetingPicker.SetContinuing(null);
        ParticipantExchange.OnInterrupt();
    }
}
