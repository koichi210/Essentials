using System;

namespace MoviePlayer
{
    /// <summary>操作の名前(設定画面・ツールチップ・画面の下の案内で同じ言葉を使う)</summary>
    internal static class ActionText
    {
        public static string Get(PlayerAction action, int shortSeconds, int middleSeconds, int longSeconds)
        {
            switch (action)
            {
                case PlayerAction.PlayPause: return "再生 / 一時停止";
                case PlayerAction.Reverse: return "逆再生 / 一時停止";
                case PlayerAction.SeekForwardShort: return Duration(shortSeconds) + "送り";
                case PlayerAction.SeekBackShort: return Duration(shortSeconds) + "戻し";
                case PlayerAction.SeekForwardMiddle: return Duration(middleSeconds) + "送り";
                case PlayerAction.SeekBackMiddle: return Duration(middleSeconds) + "戻し";
                case PlayerAction.SeekForwardLong: return Duration(longSeconds) + "送り";
                case PlayerAction.SeekBackLong: return Duration(longSeconds) + "戻し";
                case PlayerAction.StepForward: return "1コマ進む";
                case PlayerAction.StepBack: return "1コマ戻る";
                case PlayerAction.StepForward10: return "10コマ進む";
                case PlayerAction.StepBack10: return "10コマ戻る";
                case PlayerAction.GoToStart: return "最初へ";
                case PlayerAction.GoToEnd: return "最後へ";
                case PlayerAction.SpeedReset: return "速度を1.0倍に戻す";
                case PlayerAction.SpeedDown: return "速度を0.1倍ずつ下げる";
                case PlayerAction.SpeedUp: return "速度を0.1倍ずつ上げる";
                case PlayerAction.SpeedPresetUp: return "速度を一覧の次の値へ上げる";
                case PlayerAction.SpeedPresetDown: return "速度を一覧の次の値へ下げる";
                case PlayerAction.VolumeUp: return "音量を上げる";
                case PlayerAction.VolumeDown: return "音量を下げる";
                case PlayerAction.Mute: return "ミュート";
                case PlayerAction.Loop: return "ループ";
                case PlayerAction.SaveSnapshot: return "スナップショットを保存";
                case PlayerAction.CopyImage: return "映っている画像をコピー";
                case PlayerAction.Fullscreen: return "全画面";
                case PlayerAction.ExitFullscreen: return "全画面をやめる";
                case PlayerAction.Scale50: return "ウィンドウを動画の50%に";
                case PlayerAction.Scale100: return "ウィンドウを動画の100%に";
                case PlayerAction.Scale200: return "ウィンドウを動画の200%に";
                case PlayerAction.ZoomIn: return "ウィンドウを少し大きく";
                case PlayerAction.ZoomOut: return "ウィンドウを少し小さく";
                case PlayerAction.OpenFile: return "動画を開く";
                case PlayerAction.OpenSettings: return "設定を開く";
                default: return action.ToString();
            }
        }

        /// <summary>秒数を「10秒」「5分」「1分30秒」の形にする</summary>
        public static string Duration(int seconds)
        {
            int minutes = seconds / 60;
            int rest = seconds % 60;
            return (minutes > 0 ? minutes + "分" : "") + (rest > 0 || minutes == 0 ? rest + "秒" : "");
        }

        /// <summary>設定画面で入力した秒数を読む。1秒〜3時間の整数だけ</summary>
        public static bool TryReadSeconds(string text, out int seconds)
        {
            return int.TryParse((text ?? "").Trim().Normalize(System.Text.NormalizationForm.FormKC), out seconds)
                && seconds >= 1 && seconds <= 3 * 60 * 60;
        }
    }
}
