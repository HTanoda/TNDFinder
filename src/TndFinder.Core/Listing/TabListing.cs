using TndFinder.Core.Model;

namespace TndFinder.Core.Listing;

/// <summary>一覧の状態。</summary>
public enum ListingStatus
{
    /// <summary>まだ何も読んでいない (Activate されたことが無いタブ)。</summary>
    Empty,

    /// <summary>読み込み中。Items は途中まで (空のこともある)。</summary>
    Loading,

    /// <summary>今読み終えた一覧。</summary>
    Live,

    /// <summary>前回のキャッシュ。読み直しが終われば Live に替わる。</summary>
    Stale,

    /// <summary>ドライブに届かない。Items は直前まで見せていたもの。接続が戻ると自動で読み直す。</summary>
    Disconnected,

    /// <summary>届いたうえで「このフォルダは無い」と言われた。</summary>
    NotFound,

    /// <summary>その他の失敗。Message は例外の型名だけ (パスを含めない)。</summary>
    Error,
}

/// <summary>
/// タブ 1 つの一覧の<b>写し</b>。作ったあとで変わることはない (状態が変わるたびに新しいインスタンス)。
/// </summary>
public sealed class TabListing
{
    public TabListing(
        Guid tabId,
        string path,
        ListingStatus status,
        IReadOnlyList<ListingEntry> items,
        DateTimeOffset? capturedAt,
        bool truncated,
        string? message)
    {
        TabId = tabId;
        Path = path ?? "";
        Status = status;
        Items = items ?? Array.Empty<ListingEntry>();
        CapturedAt = capturedAt;
        Truncated = truncated;
        Message = message;
    }

    public Guid TabId { get; }

    /// <summary>この一覧を読んだ (読もうとした) パス。タブの IntendedPath の写しで、ここから書き戻すことはない。</summary>
    public string Path { get; }

    public ListingStatus Status { get; }

    public IReadOnlyList<ListingEntry> Items { get; }

    /// <summary>Items を読み終えた時刻 (キャッシュならその保存時刻)。途中の一覧では null。</summary>
    public DateTimeOffset? CapturedAt { get; }

    /// <summary>キャッシュが上限で切り詰められていた。</summary>
    public bool Truncated { get; }

    /// <summary>利用者向けの文 (切断・不在) か、例外の型名 (Error)。</summary>
    public string? Message { get; }

    /// <summary>状態が Error のときだけ: 例外が運んだ Windows のエラーコード (<c>ListingFailureCode.Of</c> の答え。無ければ null)。ログ用。</summary>
    public int? ErrorCode { get; init; }

    /// <summary>Activate されたことが無いタブの一覧。</summary>
    public static TabListing EmptyFor(Guid tabId) =>
        new(tabId, "", ListingStatus.Empty, Array.Empty<ListingEntry>(), null, false, null);
}
