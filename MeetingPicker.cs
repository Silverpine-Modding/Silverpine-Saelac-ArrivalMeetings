using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ArrivalMeetings;

internal static class MeetingPicker
{
    private static readonly System.Reflection.FieldInfo Buttons = AccessTools.Field(typeof(DialogBox), "lastUpperButtonOptions");
    private static readonly System.Reflection.FieldInfo Input = AccessTools.Field(typeof(DialogBox), "inputCallback");
    private static readonly System.Reflection.MethodInfo Draw = AccessTools.Method(typeof(DialogBox), "DrawUpperButtons");
    private static readonly System.Reflection.FieldInfo Draft = AccessTools.Field(typeof(DialogBox), "inputField");
    internal static TMPro.TMP_InputField? InputField(DialogBox box) => Draft.GetValue(box) as TMPro.TMP_InputField;
    private static DialogBox? continueBox;
    internal static void SetContinuing(DialogBox? box) => continueBox = box;
    private static DialogBox? lastBox;
    private static string lastText = "";
    private static int pageToken;

    internal static void Clear()
    {
        pageToken++;
        continueBox = lastBox = null;
        lastText = "";
    }

    internal static void Remember(DialogBox box, string text)
    {
        pageToken++;
        lastBox = box;
        lastText = text;
    }

    internal static void RefreshActions()
    {
        var arrival = MeetingController.Current;
        if (arrival == null || !MeetingController.IsCurrent(arrival)) return;
        if (arrival.SpeakerChanged)
        {
            arrival.SpeakerChanged = false;
            if (continueBox == arrival.Box) arrival.Box.StopContinueOnlyMode();
            ParticipantController.Refresh("The conversation continues at " + arrival.Destination + ".");
            return;
        }
        // Rebuild the pop-out actions without reanimating text or re-running the
        // previous completion callback (which may schedule an automatic NPC turn).
        Redraw(arrival.Box, removeInterrupt: continueBox != arrival.Box);
    }

    internal static void Redraw(DialogBox box, bool removeInterrupt)
    {
        if (Buttons.GetValue(box) is List<UpperButtonOption> options)
        {
            var copy = new List<UpperButtonOption>(options);
            if (removeInterrupt) copy.RemoveAll(o => o.label == "Interrupt");
            Draw.Invoke(box, new object[] { copy });
        }
    }

    internal static void Open()
    {
        if (!MeetingController.CanSelect || lastBox != DialogBox.Instance ||
            Input.GetValue(lastBox) is not Action<string> input || Buttons.GetValue(lastBox) is not List<UpperButtonOption> buttons)
        {
            MeetingController.Notify("Wait for the current dialogue action to finish.");
            return;
        }
        Arrival arrival = MeetingController.Current!;
        var speaker = NeuralNPC.currentActiveDialogNeuralNPC;
        var previous = lastText;
        int revision = MeetingController.ConversationRevision;
        // Interrupt removes the visible option but leaves the native cached list intact.
        var actions = buttons.Where(option => option.label != "Interrupt").ToList();
        List<NeuralNPC> candidates = MeetingController.Candidates(arrival, mentionedOnly: false);
        var selected = new HashSet<NeuralNPC>();
        const int pageSize = 4;
        Show(0);

        void Restore()
        {
            pageToken++;
            if (arrival.Box == null || arrival.Box != DialogBox.Instance || !arrival.Box.isOpen ||
                arrival.Box.endDialogQueued || SerializationManager.loadingSave || revision != MeetingController.ConversationRevision ||
                speaker == null || speaker != NeuralNPC.currentActiveDialogNeuralNPC) return;
            speaker.DoStartNPCMode(DialogBox.SpriteSwitchMode.Instant);
            Action<string> callback = NeuralNPC.multiDialogParticipants != null
                ? text => NeuralNPC.OnMultiInputCallback(null, text) : input;
            arrival.Box.DisplayText(previous, callback, actions);
        }

        void Show(int page)
        {
            int token = ++pageToken;
            if (!MeetingController.IsCurrent(arrival)) { Restore(); return; }
            selected.RemoveWhere(n => !MeetingController.Eligible(n, arrival));
            DialogOption Option(string label, Action action) => new(label, () =>
            {
                if (token != pageToken) return;
                if (!MeetingController.IsCurrent(arrival)) { Restore(); return; }
                action();
            }, endDialog: false);
            int pages = Math.Max(1, (candidates.Count + pageSize - 1) / pageSize);
            page = Math.Max(0, Math.Min(page, pages - 1));
            int capturedPage = page;
            var options = new List<DialogOption>();
            foreach (NeuralNPC npc in candidates.Skip(page * pageSize).Take(pageSize))
            {
                NeuralNPC guest = npc;
                if (!MeetingController.Eligible(guest, arrival)) continue;
                string location = arrival.Contains(guest.transform.GetVector2IntPosition())
                    ? "here" : "bring here";
                options.Add(Option((selected.Contains(guest) ? "[x] " : "[ ] ") + guest.GetFinalName() + " (" + location + ")", () =>
                {
                    if (!selected.Remove(guest))
                    {
                        if (selected.Count + arrival.Added < Plugin.MaxGuests.Value) selected.Add(guest);
                        else MeetingController.Notify("The guest limit for this arrival is " + Plugin.MaxGuests.Value + ".");
                    }
                    Show(capturedPage);
                }));
            }
            if (page > 0) options.Add(Option("Previous page", () => Show(capturedPage - 1)));
            if (page + 1 < pages) options.Add(Option("Next page", () => Show(capturedPage + 1)));
            if (selected.Count > 0) options.Add(Option("Add selected (" + selected.Count + ")", () =>
            {
                if (!MeetingController.CanSelect) { Restore(); return; }
                try { MeetingController.AddGuests(arrival, candidates.Where(selected.Contains)); }
                catch (Exception ex) { Plugin.Log.LogWarning("Manual arrival meeting failed: " + ex); }
                finally { Restore(); }
            }));
            options.Add(Option("Back to conversation", Restore));
            arrival.Box.DisplayTextNoDialog(
                "Meet at " + arrival.Destination + ". Select people to join the ongoing conversation.\n" +
                (Plugin.BringAbsent.Value ? "People marked 'bring here' will be moved to this room.\n" : "Only people already in this room are listed.\n") +
                (candidates.Count == 0 ? "No eligible people are available." : "Page " + (page + 1) + " of " + pages + ". " +
                    Math.Max(0, Plugin.MaxGuests.Value - arrival.Added - selected.Count) + " guest places remaining."), options.ToArray());
        }
    }
}
