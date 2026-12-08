using System.Collections.Generic;
using System.Drawing;

namespace LightLauncher.Gesture
{
    /// <summary>フックがその入力をどうするか</summary>
    internal enum HookVerdict
    {
        /// <summary>そのまま下のアプリへ渡す</summary>
        Pass,

        /// <summary>止める(下のアプリには届かない)</summary>
        Swallow,
    }

    /// <summary>入力を処理したあとにすること(フックの外で行う)</summary>
    internal abstract record GestureEffect;

    /// <summary>止めていた右クリックを、そのままの位置でアプリへ送り直す</summary>
    internal sealed record ReplayClick : GestureEffect;

    /// <summary>止めていた右ボタンの押し下げだけを送り直す(長押し・ドラッグをアプリに任せる)</summary>
    internal sealed record ReplayDown : GestureEffect;

    /// <summary>円ではなかった右ドラッグを、押した所から離した所まで送り直す</summary>
    internal sealed record ReplayDrag(Point From, Point To) : GestureEffect;

    /// <summary>ジェスチャー(時計回りの円・記録した形)だった → ランチャーを出す</summary>
    internal sealed record Triggered(Point Center) : GestureEffect;

    /// <summary>
    /// 右ボタンのジェスチャーの見張り役(Windows に頼らない部分。フックから入力を渡すと、通すか止めるかと、あとですることを返す)。
    ///
    /// ・右ボタンを押した瞬間はいったん止める(押しただけでアプリの右クリックメニューが出てしまわないように)
    /// ・動かさずに離した → ふつうの右クリックとして送り直す
    /// ・動かさずに長押し(HoldTimeoutMs) → 押し下げを送り直して、あとはアプリに任せる(長押しで出るメニュー・止まってからのドラッグ)
    /// ・動かして離した → ジェスチャー(既定は時計回りの円。Stroke があれば記録した形)ならランチャーを出す(アプリには何も届かない)。違えば右ドラッグとして送り直す
    /// ・押していないときの入力・送り直した入力・止めないと決めた入力は、そのまま通す
    /// </summary>
    internal sealed class GestureTracker
    {
        /// <summary>これより動いたら「線を描いている」</summary>
        public const int MoveThreshold = 8;

        /// <summary>動かさずにこれだけ押し続けたら、ふつうの長押しとしてアプリに任せる</summary>
        public const int HoldTimeoutMs = 400;

        /// <summary>これだけたっても離されないなら、離したのを見落としたとみなして忘れる(画面ロック等)</summary>
        public const int StaleMs = 15000;

        // 点が多すぎないよう、前の点からこれだけ動いたら記録する
        private const int SampleDistance = 3;

        private enum State
        {
            Idle,
            Pending,
            Tracking,
            PassThrough,
        }

        private readonly List<Point> _points = new List<Point>();
        private volatile StrokeTemplate _stroke;
        private State _state = State.Idle;
        private Point _start;
        private long _downTime;

        /// <summary>記録したジェスチャー。null なら時計回りの円(画面のスレッドから差し替えてよい)</summary>
        public StrokeTemplate Stroke
        {
            get => _stroke;
            set => _stroke = value;
        }

        /// <summary>押したまま、長押しかどうかの判定を待っている(この間だけ時計が要る)</summary>
        public bool NeedsTick => _state == State.Pending || _state == State.Tracking;

        public HookVerdict OnRightDown(Point at, long time, bool allowed, out GestureEffect effect)
        {
            effect = null;
            // 前の離したのを見落としていたら、ここで忘れる
            Reset();
            if (!allowed)
            {
                _state = State.PassThrough;
                return HookVerdict.Pass;
            }
            _state = State.Pending;
            _start = at;
            _downTime = time;
            _points.Add(at);
            return HookVerdict.Swallow;
        }

        public HookVerdict OnMove(Point at, long time, out GestureEffect effect)
        {
            effect = null;
            switch (_state)
            {
                case State.Pending:
                    if (DistanceSquared(at, _start) > MoveThreshold * MoveThreshold)
                    {
                        _state = State.Tracking;
                        _points.Add(at);
                    }
                    break;
                case State.Tracking:
                    if (DistanceSquared(at, _points[_points.Count - 1]) >= SampleDistance * SampleDistance)
                    {
                        _points.Add(at);
                    }
                    break;
            }
            // 動きは止めない(カーソルが動かないと円を描けない)
            return HookVerdict.Pass;
        }

        public HookVerdict OnRightUp(Point at, long time, out GestureEffect effect)
        {
            effect = null;
            State state = _state;
            switch (state)
            {
                case State.Pending:
                    Reset();
                    effect = new ReplayClick();
                    return HookVerdict.Swallow;
                case State.Tracking:
                    _points.Add(at);
                    StrokeTemplate stroke = _stroke;
                    Point center;
                    bool hit = stroke == null
                        ? CircleRecognizer.IsClockwiseCircle(_points, out center)
                        : stroke.Matches(_points, out center);
                    Point start = _start;
                    Reset();
                    effect = hit ? new Triggered(center) : new ReplayDrag(start, at);
                    return HookVerdict.Swallow;
                default:
                    Reset();
                    return HookVerdict.Pass;
            }
        }

        /// <summary>時計(NeedsTick の間だけ回す)。長押し・離したのを見落としたときの後始末</summary>
        public GestureEffect OnTick(long time)
        {
            long held = time - _downTime;
            if (_state == State.Pending && held >= HoldTimeoutMs)
            {
                _points.Clear();
                _state = State.PassThrough;
                return new ReplayDown();
            }
            if (_state == State.Tracking && held >= StaleMs)
            {
                Reset();
            }
            return null;
        }

        private void Reset()
        {
            _state = State.Idle;
            _points.Clear();
        }

        private static long DistanceSquared(Point a, Point b)
        {
            long dx = a.X - b.X;
            long dy = a.Y - b.Y;
            return dx * dx + dy * dy;
        }
    }
}
