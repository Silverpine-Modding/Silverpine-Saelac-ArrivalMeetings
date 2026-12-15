using ArrivalMeetings;
using UnityEngine;

internal static class AuditChecks
{
    internal static async Task Run(Action<bool, string> check, Func<(NeuralNPC owner, NeuralNPC alice, NeuralNPC bob)> world)
    {
        static TravelDestination Room(int x = 10)
        {
            Vector2Int tile = new(x, 0);
            MapZone.Register(tile, "Tavern");
            Turfs.Valid.Add(tile);
            return TravelLocations.Snapshot().Single(r => r.Tiles.Contains(tile));
        }
        static TravelPlan Plan(TravelDestination room, params NeuralNPC[] guests)
        {
            if (!ManualTravel.TryPlan(room, guests, out var plan, out string error)) throw new Exception(error);
            return plan!;
        }
        static async Task<Arrival> Arrive(NeuralNPC owner)
        {
            Plugin.Automatic.Value = false;
            var arrival = MeetingController.Begin(owner, "Tavern")!;
            Player.Instance.transform.Position = new(10, 0);
            owner.transform.Position = new(10, 0);
            await MeetingController.AfterTravel(Task.CompletedTask, arrival);
            return arrival;
        }
        static Action Row(string name) => GenericListUI.Instance.Rows.Single(r => r.name == name).callback;
        static Action Option(string prefix) => DialogBox.Instance.Options.Single(r => r.label.StartsWith(prefix)).callback;
        static Task Leave() => ParticipantExchange.Start(MeetingController.Participants(), Array.Empty<NeuralNPC>());
        var w = world();
        var p = Plan(Room(0), w.alice);
        check(await ManualTravel.Execute(p) && MeetingController.Current?.Added == 1 && Player.Instance.entityMover.Moves == 0,
            "explicit same-tile travel invites guests without a redundant player teleport");
        check(!w.owner.dialogElements.Any(d => d.contents.Contains("Tavern -> Tavern")), "same-tile arrival avoids a false location change");

        w = world(); p = Plan(Room(), w.alice);
        BlackScreen.Instance.DuringFadeIn = () => w.alice.Locked = true;
        check(!await ManualTravel.Execute(p) && Player.Instance.entityMover.Moves == 0 && SaveUI.Instance.Blocks == 0,
            "a guest becoming ineligible during the fade cancels before moving anyone");
        w = world(); p = Plan(Room());
        BlackScreen.Instance.DuringFadeIn = () => Plot.allPlots.Add(new() { bounds = new(10, 0, 1, 1), owners = new() { NPCName.Alice } });
        check(!await ManualTravel.Execute(p) && Player.Instance.entityMover.Moves == 0, "ownership is rechecked after fading");
        w = world(); p = Plan(Room());
        BlackScreen.Instance.DuringFadeIn = () => NeuralNPC.neuralNPCs.Remove(w.owner.npcName);
        check(!await ManualTravel.Execute(p) && Player.Instance.entityMover.Moves == 0, "unregistered speakers cannot travel on a stale plan");
        w = world(); p = Plan(Room());
        w.owner.GetComponent<EntityMover>().IgnoreMove = true;
        check(!await ManualTravel.Execute(p) && Player.Instance.transform.Position == p.Origin && SaveUI.Instance.Blocks == 0,
            "silent traveler teleport failure rolls back the player");
        w = world(); p = Plan(Room(), w.alice);
        w.alice.GetComponent<EntityMover>().IgnoreMove = true;
        check(await ManualTravel.Execute(p) && MeetingController.Current?.Added == 0 && w.alice.Releases == 1,
            "silent guest teleport failure releases the portrait and keeps the guest out of the roster");

        w = world();
        Plot.allPlots.Add(new() { bounds = new(-100000, -100000, 200000, 200000), owners = new() { NPCName.Alice } });
        Plot.allPlots.Add(new() { bounds = new(-17, -1, 2, 3), owners = new() { NPCName.Bob } });
        check(Room(-17).OwnerLabel == "Alice Vale & Bob" && Room(-16).OwnerLabel == "Alice Vale & Bob" && Room(-15).OwnerLabel == "Alice Vale",
            "large overlapping plots and negative bucket boundaries preserve exact half-open bounds");
        check(TravelLocations.Formation(new Vector2Int[] { new(99, 0), new(0, 0), new(-3, 2) }, 3).All(t => t == new Vector2Int(-3, 2)),
            "disconnected areas of equal size use a deterministic shared tile");
        w = world();
        Plot.allPlots.Add(new() { bounds = new(10, 0, 1, 1), owners = new() { NPCName.Owner } });
        Room(11); var owned = Room(10);
        w.alice.transform.Position = new(11, 0);
        Plugin.BringAbsent.Value = false;
        check(!ManualTravel.GuestsFor(owned).Contains(w.alice), "a same-named room on another property is a different destination");
        Plugin.BringAbsent.Value = true;
        check(await ManualTravel.Execute(Plan(owned, w.alice)) && w.alice.transform.Position == new Vector2Int(10, 0),
            "manual travel moves guests across a same-name property boundary");

        w = world(); w.alice.Custom = true;
        w.alice.gameObject.Components.Remove(typeof(CustomNPCHandler));
        var arrival = await Arrive(w.owner);
        check(!MeetingController.Candidates(arrival, false).Contains(w.alice) && !ManualTravel.GuestsFor(Room()).Contains(w.alice),
            "partial custom characters are excluded from arrival and travel candidates");
        Plugin.MaxGuests.Value = 1;
        check(MeetingController.AddGuests(arrival, new[] { w.alice, w.alice, w.bob }) == 1 && MeetingController.Participating(w.bob),
            "unavailable and duplicate guests do not consume the guest limit");
        w = world(); arrival = await Arrive(w.owner);
        w.alice.Custom = true;
        CustomContentDefinition_NPC.loaded[w.alice.Name] = new() { enabled = true, customPlayerCharacterDefinitionName = "test" };
        var art = CustomContentDefinition_PlayerCharacter.loaded["test"] = new() { Fail = true };
        MeetingController.AddGuests(arrival, new[] { w.alice });
        check(art.Claims == 0 && w.alice.Releases == 0, "failed custom portrait claims are released exactly once");
        art.Fail = false; art.assets.dialogSprite = null!;
        check(MeetingController.AddGuests(arrival, new[] { w.alice }) == 0 && art.Claims == 0,
            "missing custom portraits cannot leave outstanding claims");
        art.assets.dialogSprite = new();
        check(MeetingController.AddGuests(arrival, new[] { w.alice }) == 1 && art.Claims == 1, "a corrected portrait can be retried");

        w = world(); Plugin.Automatic.Value = false;
        NeuralNPC.multiDialogParticipants = new() { w.owner, w.bob };
        NeuralNPC.initialMultiDialogParticipants = new(NeuralNPC.multiDialogParticipants);
        arrival = MeetingController.Begin(w.owner, "Tavern")!;
        NeuralNPC.multiDialogParticipants.Remove(w.owner);
        Player.Instance.transform.Position = w.bob.transform.Position = new(10, 0);
        await MeetingController.AfterTravel(Task.CompletedTask, arrival);
        MeetingPicker.RefreshActions();
        check(arrival.Owner == w.bob && NeuralNPC.currentActiveDialogNeuralNPC == w.bob && w.bob.PortraitSwitches == 1,
            "a speaker left behind by native movement hands off to an actual traveler");
        w = world();
        var box = DialogBox.Instance;
        int finished = 0, sent = 0;
        box.DisplayText("Original line", _ => sent++, new() { new() { label = "Follow" }, new() { label = "Interrupt" } }, () => finished++);
        box.StartContinueOnlyMode();
        await Arrive(w.owner);
        MeetingPicker.RefreshActions();
        check(box.Displays == 1 && finished == 1 && box.Buttons.Count == 2, "refreshing arrival actions preserves queued turns without replay");
        box.StopContinueOnlyMode();
        box.Input = _ => sent++;
        MeetingPicker.RefreshActions();
        check(box.Buttons.Single().label == "Follow", "redrawing after an interruption removes the cached Interrupt action");
        MeetingPicker.Open();
        var staleBack = Option("Back");
        Option("[ ] Alice")(); staleBack();
        check(!box.NativeText && box.Options.Any(o => o.label.StartsWith("Add selected")), "old arrival options cannot replace a newer selection");
        Option("Back")(); box.Input!("hello");
        check(box.NativeText && box.Text == "Original line" && finished == 1 && sent == 1 && w.owner.PortraitSwitches == 1 &&
            box.Buttons.Single().label == "Follow", "returning restores the portrait and active input without restarting an interrupted turn");
        MeetingPicker.Open(); Option("[ ] Alice")(); Option("Add selected")(); box.Input!("group message");
        check(sent == 1 && w.alice.dialogElements.Last().contents == "group message", "picker invitations restore native group input");
        MeetingPicker.Open(); var oldOption = Option("Back");
        box.DisplayText("New native turn", _ => { }, new()); oldOption();
        check(box.Text == "New native turn", "a native text change expires lingering picker callbacks");
        box.endDialogQueued = true;
        check(!MeetingController.CanOffer && !ManualTravel.CanStart && !ParticipantController.CanEdit, "queued dialogue end disables all three actions");

        w = world(); Room(); TravelMenu.Open();
        var cancel = Row("Cancel travel / return to conversation");
        Row("Public / unowned")(); cancel();
        check(GenericListUI.Instance.gameObject.activeSelf && Row("Tavern") != null, "a prior travel page cannot close a newer one");
        TravelMenu.Cancel();
        w.alice.transform.Position = new(1, 0);
        ParticipantMenu.Open(); var oldApply = Row("Apply changes");
        Row("[ ] Alice Vale")(); oldApply();
        check(GenericListUI.Instance.gameObject.activeSelf && !ParticipantExchange.Busy, "a prior participant page cannot commit a changed selection");
        ParticipantMenu.Cancel();

        w = world(); box = DialogBox.Instance;
        w.alice.transform.Position = new(1, 0); w.alice.Answer = () => Task.FromResult("Hello.");
        SettingsUI.Instance.DialogLanguage = Language.French;
        InferenceServerSetupHandler.Instance.Translation = () => Task.FromException<string>(new Exception("No translation"));
        box.inputField.text = "Unsent draft";
        var exchange = ParticipantExchange.Start(MeetingController.Participants(), new[] { w.owner, w.alice });
        check(box.Text == "Alice Vale: Hello." && w.alice.dialogElements.Last().contents == box.Text, "translation failure keeps the generated greeting");
        box.SendInput(); await exchange;
        check(box.Displays == 1 && !box.ContinueMode && box.TalkAllowed && box.inputField.text == "Unsent draft" &&
            !w.owner.dialogElements.Any(d => d.contents == "Unsent draft"), "Continue restores the draft without submitting or replaying the greeting");
        box.Input!("next");
        check(w.alice.dialogElements.Last().contents == "next", "normal group input works after a greeting");
        w = world(); box = DialogBox.Instance; exchange = Leave();
        box.SendInput(); await exchange;
        check(!box.isOpen && box.TalkAllowed && !box.ContinueMode, "ending the last farewell leaves the next dialogue in Talk mode");
        w = world(); box = DialogBox.Instance;
        var pending = new TaskCompletionSource<string>();
        w.owner.Answer = () => pending.Task;
        exchange = Leave();
        var cancelPending = Option("Cancel remaining");
        cancelPending();
        check(SaveUI.Instance.Blocks == 0 && !w.owner.dialogElements.Any(d => d.contents.Contains("Write only")),
            "cancel removes the temporary cue synchronously before restoring saving");
        await exchange;
        var nextPending = new TaskCompletionSource<string>();
        w.owner.Answer = () => nextPending.Task;
        exchange = Leave(); cancelPending();
        check(ParticipantExchange.Busy && SaveUI.Instance.Blocks == 1, "a stale wait-screen cancel cannot affect a later exchange");
        var lateCancel = Option("Cancel remaining");
        nextPending.SetResult("Goodbye."); await Task.Yield(); lateCancel();
        check(ParticipantExchange.Busy && box.ContinueMode, "a generation cancel button expires when the speech is ready");
        Player.Instance.transform.Position = new(1, 1);
        ParticipantExchange.CheckState(); await exchange;
        check(!ParticipantExchange.Busy && box.isOpen && box.TalkAllowed && !box.ContinueMode && SaveUI.Instance.Blocks == 0,
            "moving during a farewell safely restores solo input and saving");
        pending.SetResult("Stale response");
        w = world(); box = DialogBox.Instance; box.AutoFinishAnimation = false;
        exchange = Leave(); Plugin.EnabledSetting.Value = false; box.FinishAnimation(); await exchange;
        check(!ParticipantExchange.Busy && box.isOpen && box.TalkAllowed && SaveUI.Instance.Blocks == 0, "disabling during animation does not strand a save or input lock");
        w = world(); pending = new(); w.owner.Answer = () => pending.Task;
        exchange = Leave(); DialogBox.Instance.DisplayText("Another turn", _ => { }, new()); await exchange;
        pending.SetResult("ignored");
        check(!ParticipantExchange.Busy && SaveUI.Instance.Blocks == 0 && DialogBox.Instance.Text == "Another turn",
            "new native dialogue takes precedence over an unfinished generation");
    }
}
