namespace Statsarr.Models;

/// <summary>
/// Why a title is not suggested for deletion. Rules and pages decide on this, and never on the sentence in <see cref="TitleInfo.DeletionRule"/>.
/// The numbers are stored, so add new ones at the end.
/// </summary>
public enum HoldReason
{
    /// <summary>Nothing, so only its score counts.</summary>
    None = 0,
    NoFiles = 1,
    /// <summary>A person or a tag keeps it.</summary>
    Kept = 2,
    /// <summary>It is not certain which title it is, or until when to keep it.</summary>
    Uncertain = 3,
    SharesProtectedTorrent = 4,
    Seeding = 5,
    /// <summary>Its torrent has a label that says to keep it.</summary>
    TorrentLabel = 6,
    Monitored = 7,
    /// <summary>An app did not sync, so what is known about it can be old.</summary>
    Paused = 8,
    Continuing = 9,
    /// <summary>Nobody watches the show, but it would download more, which has to stop first.</summary>
    UnmonitorFirst = 10,
    Added = 11,
    Requested = 12,
    Watched = 13,
    /// <summary>Someone is watching it, or the season or show it belongs to.</summary>
    InProgress = 14,
    /// <summary>Another season holds the show back.</summary>
    RestOfShow = 15
}

/// <summary>Who decided to keep or delete a title.</summary>
public enum ChoiceOrigin
{
    None = 0,
    Person = 1,
    /// <summary>A person who also said why.</summary>
    PersonWithReason = 2,
    /// <summary>A tag in Radarr or Sonarr, so it can only be changed there.</summary>
    Tag = 3
}
