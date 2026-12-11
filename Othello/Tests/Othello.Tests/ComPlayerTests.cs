using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Othello.Tests
{
    /// <summary>
    /// ComPlayer(COMの思考ルーチン、C++版 CComProc の移植)のテスト。
    /// </summary>
    [TestClass]
    public class ComPlayerTests
    {
        [TestMethod]
        public void TryGetMoveは常に実際に置ける手を返す()
        {
            var gm = new GameMaster();
            gm.Initialize();

            for (int level = 1; level <= 3; level++)
            {
                bool result = ComPlayer.TryGetMove(gm, gm.CurrentTurn, level, out int x, out int y);

                Assert.IsTrue(result);
                bool[,] validMoves = gm.GetValidMoves(gm.CurrentTurn);
                Assert.IsTrue(validMoves[y, x], $"level={level}が返した({x},{y})は置ける手のはず");
            }
        }

        [TestMethod]
        public void 置ける手が無い場合はfalseを返す()
        {
            var gm = new GameMaster();
            gm.Initialize();
            // 盤面を全て黒で埋めると、白はどこにも置けない
            for (int y = 0; y < GameMaster.BoardSize; y++)
            {
                for (int x = 0; x < GameMaster.BoardSize; x++)
                {
                    gm.Table[y, x] = StoneColor.Black;
                }
            }

            bool result = ComPlayer.TryGetMove(gm, StoneColor.White, 1, out _, out _);

            Assert.IsFalse(result);
        }

        [TestMethod]
        public void 角に置けるなら安全な手より角を選ぶ()
        {
            var gm = new GameMaster();
            gm.Initialize();
            // 序盤2手はランダムなので、先に3手進めておく(黒→白→黒で白の番になる)
            for (int i = 0; i < 3; i++)
            {
                bool[,] moves = gm.GetValidMoves(gm.CurrentTurn);
                bool put = false;
                for (int y = 0; y < GameMaster.BoardSize && !put; y++)
                {
                    for (int x = 0; x < GameMaster.BoardSize && !put; x++)
                    {
                        put = moves[y, x] && gm.TryPut(x, y);
                    }
                }
            }
            Assert.AreEqual(StoneColor.White, gm.CurrentTurn);

            // 白の置ける場所は角(0,0)と、盤の中ほどの安全な手(3,4)の2か所だけにする
            for (int y = 0; y < GameMaster.BoardSize; y++)
            {
                for (int x = 0; x < GameMaster.BoardSize; x++)
                {
                    gm.Table[y, x] = StoneColor.Unknown;
                }
            }
            gm.Table[0, 1] = StoneColor.Black;
            gm.Table[0, 2] = StoneColor.White;
            gm.Table[4, 4] = StoneColor.Black;
            gm.Table[4, 5] = StoneColor.White;

            for (int level = 1; level <= 5; level++)
            {
                Assert.IsTrue(ComPlayer.TryGetMove(gm, StoneColor.White, level, out int x, out int y));
                Assert.AreEqual(0, x, $"level={level}");
                Assert.AreEqual(0, y, $"level={level}");
            }
        }

        [TestMethod]
        public void 強いレベルも序盤から終局まで常に置ける手を返す()
        {
            for (int level = 4; level <= 5; level++)
            {
                var gm = new GameMaster();
                gm.Initialize();

                int safetyCount = 0;
                while (!gm.IsGameEnd && safetyCount < 200)
                {
                    StoneColor turn = gm.CurrentTurn;
                    // 相手を弱いレベル3にして、強い側(レベル4・5)を黒白どちらでも試す
                    int useLevel = (turn == StoneColor.Black) ? level : 3;
                    Assert.IsTrue(ComPlayer.TryGetMove(gm, turn, useLevel, out int x, out int y));
                    Assert.IsTrue(gm.GetValidMoves(turn)[y, x], $"level={useLevel}の({x},{y})は置ける手のはず");
                    Assert.IsTrue(gm.TryPut(x, y));
                    safetyCount++;
                }

                Assert.IsTrue(gm.IsGameEnd);
            }
        }

        [TestMethod]
        public void レベル4はレベル3より強い()
        {
            int strongWins = 0;
            int weakWins = 0;
            for (int game = 0; game < 8; game++)
            {
                StoneColor strongColor = (game % 2 == 0) ? StoneColor.Black : StoneColor.White;
                GameMaster gm = Play(strongColor, 4, 3);
                gm.CountStones(out int black, out int white);
                int strongCount = strongColor == StoneColor.Black ? black : white;
                int weakCount = strongColor == StoneColor.Black ? white : black;
                if (strongCount > weakCount)
                {
                    strongWins++;
                }
                else if (strongCount < weakCount)
                {
                    weakWins++;
                }
            }

            Assert.IsTrue(strongWins > weakWins, $"レベル4が{strongWins}勝、レベル3が{weakWins}勝");
        }

        [TestMethod]
        public void 終盤は最後まで読み切って石数の差が最大になる手を選ぶ()
        {
            // 空きマスが8〜9個の局面で、COMの手が「最善で打ち続けた場合の最終石数差」と一致するか、総当たりと比べる
            var random = new System.Random(7);
            int[][] cases = { new[] { 4, 8 }, new[] { 5, 8 }, new[] { 5, 9 } };
            foreach (int[] c in cases)
            {
                int level = c[0];
                int empties = c[1];
                for (int trial = 0; trial < 3; trial++)
                {
                    GameMaster gm = PlayRandomUntilEmpties(random, empties);
                    if (gm == null || gm.IsGameEnd)
                    {
                        continue;
                    }

                    StoneColor me = gm.CurrentTurn;
                    int optimal = Solve(gm, me);

                    Assert.IsTrue(ComPlayer.TryGetMove(gm, me, level, out int x, out int y));
                    GameMaster after = gm.Clone();
                    Assert.IsTrue(after.TryPut(x, y));
                    Assert.AreEqual(optimal, Solve(after, me), $"level={level} 空き{empties} ({x},{y})");
                }
            }
        }

        // 空きマスがemptiesになるまでランダムに打つ(途中で終局したらnull)
        private static GameMaster PlayRandomUntilEmpties(System.Random random, int empties)
        {
            var gm = new GameMaster();
            gm.Initialize();
            while (!gm.IsGameEnd)
            {
                gm.CountStones(out int black, out int white);
                if (64 - black - white <= empties)
                {
                    return gm;
                }

                var cells = new System.Collections.Generic.List<int>();
                bool[,] valid = gm.GetValidMoves(gm.CurrentTurn);
                for (int y = 0; y < GameMaster.BoardSize; y++)
                {
                    for (int x = 0; x < GameMaster.BoardSize; x++)
                    {
                        if (valid[y, x])
                        {
                            cells.Add(y * GameMaster.BoardSize + x);
                        }
                    }
                }

                int pick = cells[random.Next(cells.Count)];
                gm.TryPut(pick % GameMaster.BoardSize, pick / GameMaster.BoardSize);
            }
            return null;
        }

        // meから見た、両者が最善を尽くしたときの最終石数差(me - 相手)
        private static int Solve(GameMaster gm, StoneColor me)
        {
            if (gm.IsGameEnd)
            {
                gm.CountStones(out int black, out int white);
                return me == StoneColor.Black ? black - white : white - black;
            }

            StoneColor mover = gm.CurrentTurn;
            bool[,] valid = gm.GetValidMoves(mover);
            bool first = true;
            int best = 0;
            for (int y = 0; y < GameMaster.BoardSize; y++)
            {
                for (int x = 0; x < GameMaster.BoardSize; x++)
                {
                    if (!valid[y, x])
                    {
                        continue;
                    }

                    GameMaster next = gm.Clone();
                    next.TryPut(x, y);
                    int value = Solve(next, me);
                    if (first || (mover == me ? value > best : value < best))
                    {
                        best = value;
                        first = false;
                    }
                }
            }
            return best;
        }

        // strongColorがstrongLevel、相手がweakLevelで最後まで打った対局
        private static GameMaster Play(StoneColor strongColor, int strongLevel, int weakLevel)
        {
            var gm = new GameMaster();
            gm.Initialize();
            for (int i = 0; i < 200 && !gm.IsGameEnd; i++)
            {
                int level = gm.CurrentTurn == strongColor ? strongLevel : weakLevel;
                Assert.IsTrue(ComPlayer.TryGetMove(gm, gm.CurrentTurn, level, out int x, out int y));
                Assert.IsTrue(gm.TryPut(x, y));
            }
            return gm;
        }

        [TestMethod]
        public void COMvsCOMで最後まで打つと例外なく終局する()
        {
            var gm = new GameMaster();
            gm.Initialize();

            int safetyCount = 0;
            while (!gm.IsGameEnd && safetyCount < 200)
            {
                bool moved = ComPlayer.TryGetMove(gm, gm.CurrentTurn, 3, out int x, out int y);
                Assert.IsTrue(moved, "終局していないのに置ける手が無いのはおかしい");
                Assert.IsTrue(gm.TryPut(x, y), "ComPlayerが返した手はTryPutで必ず成功するはず");
                safetyCount++;
            }

            Assert.IsTrue(gm.IsGameEnd);
            // 終局は必ずしも盤面が埋まりきるとは限らない(両者とも置けなくなれば途中でも終局する)
            gm.CountStones(out int black, out int white);
            Assert.IsTrue(black + white >= 4 && black + white <= 64);
        }
    }
}
