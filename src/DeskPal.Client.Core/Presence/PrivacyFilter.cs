using DeskPal.Shared.Presence;

namespace DeskPal.Client.Core.Presence;

public static class PrivacyFilter
{
    /// <summary>
    /// What is sent to a Room: <see cref="Apply"/>, then paused sharing shown as away. The local status, the
    /// debouncing and the stats still know it is paused; only the Room sees away.
    /// </summary>
    public static PresenceSnapshot ForRoom(CommittedPresence committed, PrivacyProfile profile) => HidePaused(Apply(committed, profile));

    /// <summary>Away since sharing was paused, with nothing else: the same as real away time, so nobody can tell it apart.</summary>
    public static PresenceSnapshot HidePaused(PresenceSnapshot snapshot) => snapshot.State == PresenceState.Paused
        ? new PresenceSnapshot { State = PresenceState.Away, Since = snapshot.Since, Client = snapshot.Client }
        : snapshot;

    /// <summary>
    /// Produces what a Room is allowed to see, based on this member's privacy profile in that Room. The category is
    /// part of the state (in a video, in a game), so it is shown at every level; the app and the title are not.
    /// </summary>
    public static PresenceSnapshot Apply(CommittedPresence committed, PrivacyProfile profile)
    {
        var presence = committed.Presence;
        var snapshot = new PresenceSnapshot
        {
            State = presence.State,
            Since = committed.Since,
        };

        if (presence.Category == ActivityCategory.None)
        {
            return snapshot;
        }

        return profile.LevelFor(presence.Category) switch
        {
            PrivacyLevel.Detail => snapshot with { Category = presence.Category, AppDisplayName = presence.AppDisplayName, Detail = presence.Detail },
            PrivacyLevel.Category => snapshot with { Category = presence.Category, AppDisplayName = presence.AppDisplayName },
            _ => snapshot with { Category = presence.Category },
        };
    }
}