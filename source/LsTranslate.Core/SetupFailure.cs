using System.Net;
using System.Net.Http;

namespace LsTranslate.Core;

public enum SetupFailure
{
    MissingFolder, UnsafePath, Integrity, Redirect, HttpStatus, Space, Cancelled, TimedOut,
    VcRuntime, Network, Interrupted, UnexpectedResponse, Access, Storage
}

internal sealed class SetupException(SetupFailure kind,HttpStatusCode? status=null) : IOException(kind.ToString())
{
    public SetupFailure Kind => kind;
    public HttpStatusCode? Status => status;
}

public readonly record struct SetupIssue(SetupFailure Kind,int? HttpCode=null)
{
    public static SetupIssue Classify(Exception error,bool cancelled=false) => error switch
    {
        SetupException setup => new(setup.Kind,setup.Status is { } code ? (int)code : null),
        OperationCanceledException => new(cancelled ? SetupFailure.Cancelled : SetupFailure.TimedOut),
        DirectoryNotFoundException => new(SetupFailure.MissingFolder),
        InvalidDataException => new(SetupFailure.Integrity),
        HttpRequestException or HttpIOException => new(SetupFailure.Network),
        UnauthorizedAccessException => new(SetupFailure.Access),
        ArgumentException or NotSupportedException => new(SetupFailure.UnsafePath),
        IOException io when (io.HResult&0xffff) is 0x27 or 0x70 => new(SetupFailure.Space),
        _ => new(SetupFailure.Storage)
    };

    public string Text => Kind switch
    {
        SetupFailure.MissingFolder => "保存済みの assets フォルダーが見つかりません。既存 assets を選び直すか、ダウンロードを開始してください。",
        SetupFailure.UnsafePath => "この保存先は使えません。リンクやネットワーク経由ではない、ローカルの固定ドライブ上のフォルダーを選んでください。",
        SetupFailure.Integrity => "準備ファイルの照合に失敗しました。不足、サイズ、SHA256 を確認するか、別の assets を選んでください。",
        SetupFailure.Redirect => "公式配布先から未許可の転送先へ案内されたため、ダウンロードを停止しました。",
        SetupFailure.HttpStatus => HttpCode is >=100 and <=599
            ? $"公式配布先が HTTP {HttpCode} を返しました。時間をおいて再開してください。"
            : "公式配布先がダウンロードに応答できませんでした。",
        SetupFailure.Space => "空き容量が足りません。約5 GB確保してから再開してください。",
        SetupFailure.Cancelled => "中止しました。ダウンロードはもう一度開始すると続けられます。",
        SetupFailure.TimedOut => "処理がタイムアウトしました。接続を確認し、もう一度開始してください。",
        SetupFailure.VcRuntime => "Microsoft Visual C++ x64 ランタイムが必要です。セットアップの公式案内から入れ、再検査してください。",
        SetupFailure.Network => "公式配布先との通信に失敗しました。接続を確認して再開してください。",
        SetupFailure.Interrupted => "転送が途中で終了しました。接続を確認し、もう一度開始すると続けられます。",
        SetupFailure.UnexpectedResponse => "公式配布先の応答形式・サイズ・再開位置を確認できませんでした。",
        SetupFailure.Access => "保存先を読み書きできません。フォルダーのアクセス権を確認してください。",
        _ => "準備ファイルを読み書きできません。保存先を確認してください。"
    };
}
