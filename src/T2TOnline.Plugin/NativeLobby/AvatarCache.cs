#if HAS_INTEROP
using System;
using System.Collections.Generic;
using UnityEngine;
namespace T2TOnline.Plugin.NativeLobby;
internal enum AvatarSize
{
    /// <summary>Steam's small avatar (32 x 32 in practice).</summary>
    Small = 0,

    /// <summary>Steam's medium avatar (64 x 64 in practice): friends lists and the browser's rows.</summary>
    Medium = 1,

    /// <summary>Steam's large avatar (184 x 184 in practice): a seat in the lobby.</summary>
    Large = 2,
}

/// <summary>Where an avatar is on its way to the screen (<see cref="AvatarCache.Get(ulong, AvatarSize, out AvatarStatus)"/>).</summary>
internal enum AvatarStatus
{
    /// <summary>Steam hasn't given the image yet, or it is being read: show the placeholder and ask again later.</summary>
    Loading,

    /// <summary>There is a texture.</summary>
    Ready,

    /// <summary>There is no avatar to show: the player has none, Steam never gave one, or Steam can't be asked. Show the game's art.</summary>
    None,
}


internal static class AvatarCache
{
    public const int Capacity = 0;
    public static readonly TimeSpan RetireFor = TimeSpan.Zero;
    public static bool FlipRows { get; set; }
    public static int Version => 0;
    public static int Count => 0;
    public static Texture2D? Get(ulong peer, AvatarSize size, out AvatarStatus status) { status = AvatarStatus.None; return null; }
    public static Texture2D? Get(ulong peer, AvatarSize size) => null;
    public static AvatarStatus StatusOf(ulong peer, AvatarSize size) => AvatarStatus.None;
    public static void SetStandIn(ulong standIn, ulong peer) { }
    public static void SetSeated(IEnumerable<ulong>? peers) { }
    public static void Update() { }
    public static void Clear() { }
}
#endif
