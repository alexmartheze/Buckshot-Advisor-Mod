using System.Text.Json;
using System.Text.Json.Serialization;

namespace BuckshotAdvisor.Core.Overlay;

/// <summary>
/// The wire format between the advisor and the overlay process: one JSON object per line on the
/// overlay's standard input.
///   {"type":"advice","advice":{...}}   show this advice
///   {"type":"status","status":"..."}  show a one-line message instead
///   {"type":"status","status":"Sign the waiver.","name":"ab"}
///                                      the same, with the waiver's name slots under it ("" = empty)
///   {"type":"explain","explanations":[{"move":"...","winPercent":"74%","lines":["..."]}]}
///                                      why each move of the advice just sent gets its win chance
///   {"type":"quit"}                    close the overlay
///   {"type":"cheat","on":true}         cheat mode is on (or off): the overlay looks the part
///   {"type":"shellsSeen","on":true}    cheat mode showed this load's shells, so moves still count as cheat
///                                      mode once it is off (or no longer): the next picture says so
///   {"type":"volume","volume":0.8}     the game's volume, 0 to 1: the overlay's sounds follow it
///   {"type":"cue","cue":"Lucky"}       play one of the overlay's sounds (see SoundCue)
///   {"type":"gameUpdated"}             the game is newer than the mod: show the pop-up that says so
///                                      (OverlayForm.ShowGameUpdated), until the player acknowledges it
///   {"type":"stats","stats":{"moves":[...]}}
///                                      the moves of the match just ended, after the status with its
///                                      recap, or so far, after a death it goes on from: the panel offers the detailed stats window until the
///                                      next match (see StatusText.KeepsStats)
///
/// Two lines go the other way, on the overlay's standard output:
///   {"type":"cheat","on":true}         the player flipped the switch behind the screws: the advisor should
///                                      start (or stop) using the real shell order
///   {"type":"blind","on":true}         the player turned blind mode on or off, for the stats: each move
///                                      says whether it was played blind
/// </summary>
public sealed record OverlayMessage
{
    // Which kind of message this is (one of the *Type names below).
    public string Type { get; init; } = "";
    // With an advice message: the advice to show.
    public Advice? Advice { get; init; }
    // With a status message: the line to show.
    public string? Status { get; init; }
    /// <summary>With a status: the name typed on the waiver so far, drawn in its slots under it.</summary>
    public string? Name { get; init; }
    // With an explain message: why each move gets its number.
    public IReadOnlyList<MoveExplanation>? Explanations { get; init; }
    /// <summary>With a cheat, blind or shells seen message: whether it is on.</summary>
    public bool? On { get; init; }
    /// <summary>With a volume message: the game's volume, 0 to 1.</summary>
    public double? Volume { get; init; }
    /// <summary>With a cue message: the sound to play.</summary>
    public SoundCue? Cue { get; init; }
    /// <summary>With a stats message: the moves of the match just ended.</summary>
    public MatchStats? Stats { get; init; }

    // The "type" values used on the wire.
    public const string AdviceType = "advice", StatusType = "status", QuitType = "quit", ExplainType = "explain", CheatType = "cheat", VolumeType = "volume", CueType = "cue", GameUpdatedType = "gameUpdated", StatsType = "stats", BlindType = "blind", ShellsSeenType = "shellsSeen";

    // Shortcuts that build each kind of message.
    public static OverlayMessage ForAdvice(Advice a) => new() { Type = AdviceType, Advice = a };
    public static OverlayMessage ForStatus(string s, string? name = null) => new() { Type = StatusType, Status = s, Name = name };
    public static OverlayMessage ForExplanations(IReadOnlyList<MoveExplanation> e) => new() { Type = ExplainType, Explanations = e };
    public static OverlayMessage Quit() => new() { Type = QuitType };
    public static OverlayMessage ForCheat(bool on) => new() { Type = CheatType, On = on };
    public static OverlayMessage ForBlind(bool on) => new() { Type = BlindType, On = on };
    public static OverlayMessage ForShellsSeen(bool on) => new() { Type = ShellsSeenType, On = on };
    public static OverlayMessage ForVolume(double volume) => new() { Type = VolumeType, Volume = volume };
    public static OverlayMessage ForCue(SoundCue cue) => new() { Type = CueType, Cue = cue };
    public static OverlayMessage GameUpdated() => new() { Type = GameUpdatedType };
    public static OverlayMessage ForStats(MatchStats stats) => new() { Type = StatsType, Stats = stats };

    // JSON settings shared by both processes.
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
        // NaN and Infinity go over as "NaN" and "Infinity" instead of throwing: a bad number must
        // never take a line (or the flash's end, which shows its held lines) down with it.
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>One line of JSON, no trailing newline.</summary>
    public string ToLine() => JsonSerializer.Serialize(this, Options);

    /// <summary>Parses one line; returns null for blank or malformed lines instead of throwing.</summary>
    public static OverlayMessage? TryParse(string? line)
    {
        // Blank line: nothing to read.
        if (string.IsNullOrWhiteSpace(line)) return null;
        try { return JsonSerializer.Deserialize<OverlayMessage>(line, Options); }
        catch (JsonException) { return null; }
    }
}
