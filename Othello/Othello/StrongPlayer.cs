using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Othello
{
    /// <summary>
    /// 強いCOM(レベル4・5)。先読み(αβ法の反復深化)＋評価関数で手を選ぶ。
    ///
    /// 盤面は64ビットの整数2つ(自分の石・相手の石)で持つ。ビットの番号は y*8+x(GameMaster.Tableの[y,x]と同じ並び)。
    /// 評価は「マスの重み(角は大きく、角の隣は小さく)」＋「置ける手の数の差(モビリティ)」＋「終盤は石数の差」。
    /// 空きマスが少なくなったら、最後まで全部読んで石数の差が最大になる手を選ぶ(完全読み)。
    /// 制限時間までに読み終わらなかったときは、読み終えた深さまでの結果を使う。
    ///
    /// 1回の探索ごとにインスタンスを作るので、別スレッドから呼んでも他の探索と干渉しない。
    /// </summary>
    sealed class StrongPlayer
    {
        // 方向(0=右 1=左 2=下 3=上 4=右下 5=左下 6=右上 7=左上)
        private const ulong _notColumn0 = 0xfefefefefefefefeUL; // x=0のマスを除く(右へ回り込んだ分を消す)
        private const ulong _notColumn7 = 0x7f7f7f7f7f7f7f7fUL; // x=7のマスを除く(左へ回り込んだ分を消す)

        // マスの重み(正=良い場所、負=避けたい場所)。[y*8+x]
        private static readonly int[] _weights =
        {
            120, -30,  10,   5,   5,  10, -30, 120,
            -30, -50,  -3,  -3,  -3,  -3, -50, -30,
             10,  -3,   2,   1,   1,   2,  -3,  10,
              5,  -3,   1,   0,   0,   1,  -3,   5,
              5,  -3,   1,   0,   0,   1,  -3,   5,
             10,  -3,   2,   1,   1,   2,  -3,  10,
            -30, -50,  -3,  -3,  -3,  -3, -50, -30,
            120, -30,  10,   5,   5,  10, -30, 120,
        };

        private const int _winScale = 10000;

        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private readonly Random _random = new Random();
        private long _timeLimitMs;
        private bool _aborted;
        private int _nodeCount;

        /// <summary>
        /// colorの次の一手を決める。置ける場所が無ければfalseを返す。
        /// levelは4(深さ6・空き8マスで完全読み)か5(深さ最大10・空き12マスで完全読み)。
        /// </summary>
        public static bool TryGetMove(GameMaster gm, StoneColor color, int level, out int x, out int y)
        {
            x = -1;
            y = -1;

            ulong me;
            ulong opp;
            ToBitboards(gm, color, out me, out opp);

            ulong moves = GetMoves(me, opp);
            if (moves == 0)
            {
                return false;
            }

            int depth;
            int exactEmpties;
            long timeMs;
            if (level >= 5)
            {
                depth = 10;
                exactEmpties = 12;
                timeMs = 2500;
            }
            else
            {
                depth = 6;
                exactEmpties = 8;
                timeMs = 800;
            }

            int index = new StrongPlayer().Choose(me, opp, depth, exactEmpties, timeMs);
            x = index % GameMaster.BoardSize;
            y = index / GameMaster.BoardSize;
            return true;
        }

        private static void ToBitboards(GameMaster gm, StoneColor color, out ulong me, out ulong opp)
        {
            me = 0;
            opp = 0;
            for (int y = 0; y < GameMaster.BoardSize; y++)
            {
                for (int x = 0; x < GameMaster.BoardSize; x++)
                {
                    StoneColor stone = gm.Table[y, x];
                    if (stone == StoneColor.Unknown)
                    {
                        continue;
                    }

                    ulong bit = 1UL << (y * GameMaster.BoardSize + x);
                    if (stone == color)
                    {
                        me |= bit;
                    }
                    else
                    {
                        opp |= bit;
                    }
                }
            }
        }

        /// <summary>
        /// 打つ手(0〜63)を返す。置ける手が1つ以上あることが前提。
        /// </summary>
        private int Choose(ulong me, ulong opp, int maxDepth, int exactEmpties, long timeMs)
        {
            ulong movesBits = GetMoves(me, opp);
            List<int> moves = ListMoves(movesBits);
            if (moves.Count == 1)
            {
                return moves[0];
            }

            // 同じ評価の手が並んだとき毎回同じ手にならないよう、先に並びを混ぜておく(以降の並べ替えは安定させる)
            Shuffle(moves);
            OrderByWeight(moves);

            int empties = 64 - PopCount(me | opp);
            int best = moves[0];

            // 完全読み(制限時間内に読み切れたときだけ採用する)
            if (empties <= exactEmpties)
            {
                _timeLimitMs = timeMs + 1500;
                int exactBest;
                if (SearchRoot(me, opp, moves, empties, true, out exactBest))
                {
                    return exactBest;
                }
            }

            // 反復深化: 浅い深さから順に読み、時間切れになったらそれまでに読み終えた最後の深さの結果を使う
            // 完全読みで時間を使った後でも、ここから改めて制限時間ぶん読めるように計り直す
            _stopwatch.Restart();
            _timeLimitMs = timeMs;
            for (int depth = 1; depth <= maxDepth && depth <= empties; depth++)
            {
                int depthBest;
                if (!SearchRoot(me, opp, moves, depth, false, out depthBest))
                {
                    break;
                }

                best = depthBest;
                // 前の深さで一番良かった手を先頭にして、次の深さでの枝刈りを効きやすくする
                moves.Remove(best);
                moves.Insert(0, best);
            }

            return best;
        }

        /// <summary>
        /// 根(今の局面)の全候補を指定の深さで評価して一番良い手を返す。時間切れで読み切れなければfalse。
        /// </summary>
        private bool SearchRoot(ulong me, ulong opp, List<int> moves, int depth, bool exact, out int bestMove)
        {
            _aborted = false;
            _nodeCount = 0;
            bestMove = moves[0];
            int alpha = -int.MaxValue;
            int beta = int.MaxValue;

            foreach (int move in moves)
            {
                ulong flips = GetFlips(me, opp, move);
                ulong newMe = me | (1UL << move) | flips;
                ulong newOpp = opp & ~flips;

                int score = -Search(newOpp, newMe, depth - 1, -beta, -alpha, exact, false);
                if (_aborted)
                {
                    return false;
                }

                if (score > alpha)
                {
                    alpha = score;
                    bestMove = move;
                }
            }

            return true;
        }

        /// <summary>
        /// meの手番の局面の評価値(meにとっての良さ)を返す。αβ法のnegamax。
        /// exact=trueのときは最後まで読み、評価値は終局時の石数の差。
        /// </summary>
        private int Search(ulong me, ulong opp, int depth, int alpha, int beta, bool exact, bool passed)
        {
            if ((++_nodeCount & 1023) == 0 && _stopwatch.ElapsedMilliseconds > _timeLimitMs)
            {
                _aborted = true;
            }

            if (_aborted)
            {
                return 0;
            }

            ulong movesBits = GetMoves(me, opp);
            if (movesBits == 0)
            {
                if (GetMoves(opp, me) == 0)
                {
                    // 終局: 石数の差を勝ち負けの大きさに直して返す(どちらが勝つかを最優先にする)
                    int diff = PopCount(me) - PopCount(opp);
                    return diff * _winScale / 64 + Math.Sign(diff) * _winScale;
                }

                // パス
                return -Search(opp, me, depth, -beta, -alpha, exact, true);
            }

            if (!exact && depth <= 0)
            {
                return Evaluate(me, opp, movesBits);
            }

            List<int> moves = ListMoves(movesBits);
            if (depth >= 3 || exact)
            {
                OrderByWeight(moves);
            }

            int best = -int.MaxValue;
            foreach (int move in moves)
            {
                ulong flips = GetFlips(me, opp, move);
                ulong newMe = me | (1UL << move) | flips;
                ulong newOpp = opp & ~flips;

                int score = -Search(newOpp, newMe, depth - 1, -beta, -alpha, exact, false);
                if (_aborted)
                {
                    return 0;
                }

                if (score > best)
                {
                    best = score;
                    if (score > alpha)
                    {
                        alpha = score;
                        if (alpha >= beta)
                        {
                            break;
                        }
                    }
                }
            }

            return best;
        }

        /// <summary>
        /// 局面の評価値(meにとっての良さ。大きいほど良い)。
        /// </summary>
        private static int Evaluate(ulong me, ulong opp, ulong myMoves)
        {
            int score = 0;

            // マスの重み
            for (ulong bits = me; bits != 0; bits &= bits - 1)
            {
                score += _weights[LowestIndex(bits)];
            }
            for (ulong bits = opp; bits != 0; bits &= bits - 1)
            {
                score -= _weights[LowestIndex(bits)];
            }

            // 置ける手の数の差(多いほど動きやすい)
            int myMobility = PopCount(myMoves);
            int oppMobility = PopCount(GetMoves(opp, me));
            score += (myMobility - oppMobility) * 8;

            // 終盤に近づいたら石数も効かせる
            int empties = 64 - PopCount(me | opp);
            if (empties <= 20)
            {
                score += (PopCount(me) - PopCount(opp)) * 3;
            }

            return score;
        }

        #region ビットボードの操作

        private static ulong Shift(ulong bits, int dir)
        {
            switch (dir)
            {
                case 0: return (bits << 1) & _notColumn0;
                case 1: return (bits >> 1) & _notColumn7;
                case 2: return bits << 8;
                case 3: return bits >> 8;
                case 4: return (bits << 9) & _notColumn0;
                case 5: return (bits << 7) & _notColumn7;
                case 6: return (bits >> 7) & _notColumn0;
                default: return (bits >> 9) & _notColumn7;
            }
        }

        /// <summary>
        /// meが置ける場所のビット集合。
        /// </summary>
        private static ulong GetMoves(ulong me, ulong opp)
        {
            ulong empty = ~(me | opp);
            ulong moves = 0;

            for (int dir = 0; dir < 8; dir++)
            {
                ulong t = Shift(me, dir) & opp;
                for (int i = 0; i < 5; i++)
                {
                    t |= Shift(t, dir) & opp;
                }
                moves |= Shift(t, dir) & empty;
            }

            return moves;
        }

        /// <summary>
        /// meがmove(0〜63)に置いたときにひっくり返る石のビット集合。
        /// </summary>
        private static ulong GetFlips(ulong me, ulong opp, int move)
        {
            ulong start = 1UL << move;
            ulong flips = 0;

            for (int dir = 0; dir < 8; dir++)
            {
                ulong line = 0;
                ulong t = Shift(start, dir);
                while (t != 0 && (t & opp) != 0)
                {
                    line |= t;
                    t = Shift(t, dir);
                }

                if ((t & me) != 0)
                {
                    flips |= line;
                }
            }

            return flips;
        }

        private static int PopCount(ulong bits)
        {
            bits = bits - ((bits >> 1) & 0x5555555555555555UL);
            bits = (bits & 0x3333333333333333UL) + ((bits >> 2) & 0x3333333333333333UL);
            bits = (bits + (bits >> 4)) & 0x0f0f0f0f0f0f0f0fUL;
            return (int)((bits * 0x0101010101010101UL) >> 56);
        }

        // 一番下のビットの番号(bitsは0でないこと)
        private static readonly int[] _deBruijnIndex =
        {
            0, 1, 48, 2, 57, 49, 28, 3, 61, 58, 50, 42, 38, 29, 17, 4,
            62, 55, 59, 36, 53, 51, 43, 22, 45, 39, 33, 30, 24, 18, 12, 5,
            63, 47, 56, 27, 60, 41, 37, 16, 54, 35, 52, 21, 44, 32, 23, 11,
            46, 26, 40, 15, 34, 20, 31, 10, 25, 14, 19, 9, 13, 8, 7, 6,
        };

        private static int LowestIndex(ulong bits)
        {
            ulong lowest = bits & (~bits + 1);
            return _deBruijnIndex[(lowest * 0x03f79d71b4cb0a89UL) >> 58];
        }

        private static List<int> ListMoves(ulong movesBits)
        {
            List<int> list = new List<int>(16);
            for (ulong bits = movesBits; bits != 0; bits &= bits - 1)
            {
                list.Add(LowestIndex(bits));
            }
            return list;
        }

        #endregion

        /// <summary>
        /// 重みの大きい(良い場所の)手を先に調べる。枝刈りが効きやすくなる。同じ重みの手は元の順のまま(安定ソート)。
        /// </summary>
        private static void OrderByWeight(List<int> moves)
        {
            for (int i = 1; i < moves.Count; i++)
            {
                int move = moves[i];
                int weight = _weights[move];
                int j = i - 1;
                while (j >= 0 && _weights[moves[j]] < weight)
                {
                    moves[j + 1] = moves[j];
                    j--;
                }
                moves[j + 1] = move;
            }
        }

        private void Shuffle(List<int> moves)
        {
            for (int i = moves.Count - 1; i > 0; i--)
            {
                int j = _random.Next(i + 1);
                int tmp = moves[i];
                moves[i] = moves[j];
                moves[j] = tmp;
            }
        }
    }
}
