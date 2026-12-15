# Arrival Meetings 1.2.2

## Travel and meeting guests

- Travel now honors an explicit invitation even when the group is already on the arrival tile. Characters can still share a single valid tile.
- Rooms with the same name on different properties have separate guest lists when bringing absent NPCs is disabled. Named NPC Property transfers take precedence on managed tiles.
- Travel rechecks ownership, guests, the active conversation and the destination after the fade. Failed moves trigger cleanup and the plugin reports partial guest arrivals.
- Automatic invitations skip ambiguous names. If the original speaker stays behind, a traveler takes over the conversation.

## Participants and dialogue

- Continue acknowledges the NPC's greeting or farewell and preserves your unsent draft. The final greeting stays visible without replaying its animation.
- Canceling a pending line removes its temporary instruction before saving resumes. Old selections and delayed replies cannot apply to a newer exchange.
- A failed translation shows the original line. A failed custom portrait load releases its claim so you can retry.
- Returning from Meet on arrival restores the portrait and active input. The Participants and Travel lists still use their Cancel rows and hide the debug X.

## Performance and settings

- The room catalog indexes nearby plots. Placement scans each connected area once, and guest matching indexes names once per search.
- Menu pages reuse their owner and NPC lists. The plugin rechecks selected characters before making changes.
- You can adjust the amount of recent dialogue used for automatic invitations in Settings. The duration slider saves once per drag.

## Installation

Requires Silverpine 1.7.3, BepInEx 5, and
[Modding Tools 1.9.3 or newer](https://github.com/Silverpine-Modding/Silverpine-Saelac-Modding-Tools/releases).

Close Silverpine and extract the ZIP's `ArrivalMeetings` folder into
`BepInEx/plugins/`, replacing an older copy. The standalone DLL is also provided.
Keep a single installed copy of `ArrivalMeetings.dll`, then restart the game.

## Validation

The release build completed without warnings or errors. All 206 automated checks passed.
All 50 staged Unity checks passed, covering native menus, farewell dialogue, both travel paths,
guest rejoining, portrait restoration and save locks. The session used fixed local replies
and did not load a save.
Live model interpretation and save/reload behavior remain unverified.

Created by Saelac and ChatGPT.
