using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using StandardTemplate.Wpf;
using StandardTemplate.Wpf.Tests;

namespace FileArranger.Tests
{
    /// <summary>
    /// ListBoxEx/ListViewEx(_Common/Wpf/WpfListBoxEx.cs)のクリックとShift+クリックの組み合わせのテスト。
    /// 表示しないウィンドウに載せ、マウスのイベントだけを発生させる(本物のマウス・キーボードは動かさない)。
    /// </summary>
    [TestClass]
    public class ListBoxDragSelectTests
    {
        private const int VK_LSHIFT = 0xA0;
        private const int VK_LCONTROL = 0xA2;

        // 呼び出したスレッドのキー状態だけを書き換える(他のアプリやほかのスレッドには影響しない)
        [DllImport("user32.dll")]
        private static extern bool SetKeyboardState(byte[] keyState);

        [TestMethod]
        public void クリックした行からShiftクリックした行までが選択される()
        {
            RunWithEachList(list =>
            {
                Click(list, 4);
                Click(list, 9, VK_LSHIFT);
                AssertSelected(list, 4, 5, 6, 7, 8, 9);
            });
        }

        [TestMethod]
        public void 未選択でShiftクリックした後でも次にクリックした行が起点になる()
        {
            // 未選択でのShift+クリックは起点が1行目になる。それが次のクリックの後まで残っていた不具合の再現
            RunWithEachList(list =>
            {
                Click(list, 2, VK_LSHIFT);
                AssertSelected(list, 0, 1, 2);
                Click(list, 4);
                Click(list, 9, VK_LSHIFT);
                AssertSelected(list, 4, 5, 6, 7, 8, 9);
            });
        }

        [TestMethod]
        public void 続けてShiftクリックしても起点は最初にクリックした行のまま()
        {
            RunWithEachList(list =>
            {
                Click(list, 4);
                Click(list, 9, VK_LSHIFT);
                Click(list, 2, VK_LSHIFT);
                AssertSelected(list, 2, 3, 4);
            });
        }

        [TestMethod]
        public void Shiftクリックの後に別の行をクリックすると起点が移る()
        {
            RunWithEachList(list =>
            {
                Click(list, 4);
                Click(list, 9, VK_LSHIFT);
                Click(list, 7);
                Click(list, 5, VK_LSHIFT);
                AssertSelected(list, 5, 6, 7);
            });
        }

        [TestMethod]
        public void Ctrlクリックした行もShiftクリックの起点になる()
        {
            RunWithEachList(list =>
            {
                Click(list, 1);
                Click(list, 5, VK_LCONTROL);
                AssertSelected(list, 1, 5);
                Click(list, 7, VK_LSHIFT);
                AssertSelected(list, 5, 6, 7);
            });
        }

        [TestMethod]
        public void 同じ文字の行があって起点を決められなくてもクリックで例外にならない()
        {
            StaRunner.Run(() =>
            {
                ListBox list = new ListBoxEx { SelectionMode = SelectionMode.Extended };
                VirtualizingPanel.SetIsVirtualizing(list, true);
                for (int i = 0; i < 300; i++)
                {
                    list.Items.Add((i % 200).ToString());
                }
                Host(list, () =>
                {
                    ScrollToEnd(list);
                    Click(list, 299);
                });
            });
        }

        private static void ScrollToEnd(ListBox list)
        {
            FindScrollViewer(list).ScrollToEnd();
            list.UpdateLayout();
        }

        private static ScrollViewer FindScrollViewer(DependencyObject root)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                ScrollViewer found = (child as ScrollViewer) ?? FindScrollViewer(child);
                if (found != null)
                {
                    return found;
                }
            }
            return null;
        }

        private static void RunWithEachList(Action<ListBox> action)
        {
            StaRunner.Run(() =>
            {
                foreach (ListBox list in new ListBox[] { new ListBoxEx(), new ListViewEx() })
                {
                    list.SelectionMode = SelectionMode.Extended;
                    for (int i = 0; i < 12; i++)
                    {
                        list.Items.Add("row" + i);
                    }
                    Host(list, () => action(list));
                }
            });
        }

        private static void Host(ListBox list, Action action)
        {
            // WS_VISIBLEを付けていないので画面には出ない
            HwndSourceParameters p = new HwndSourceParameters("ListBoxDragSelectTests", 300, 600)
            {
                WindowStyle = unchecked((int)0x80000000)
            };
            using (HwndSource source = new HwndSource(p))
            {
                list.Width = 300;
                list.Height = 600;
                source.RootVisual = list;
                list.UpdateLayout();
                try
                {
                    action();
                }
                finally
                {
                    SetKeyboardState(new byte[256]);
                }
            }
        }

        private static void Click(ListBox list, int index, int modifier = 0)
        {
            byte[] keys = new byte[256];
            if (modifier != 0)
            {
                keys[modifier] = 0x80;
            }
            ModifierKeys expected = (modifier == VK_LSHIFT) ? ModifierKeys.Shift
                : (modifier == VK_LCONTROL) ? ModifierKeys.Control : ModifierKeys.None;
            // テスト中に人がキーを打つと本物のキー状態が混ざることがあるので、狙った状態になるまでやり直す
            for (int retry = 0; retry < 100; retry++)
            {
                SetKeyboardState(keys);
                if (Keyboard.Modifiers == expected)
                {
                    break;
                }
                Thread.Sleep(50);
            }
            Assert.AreEqual(expected, Keyboard.Modifiers, "修飾キーの準備");

            UIElement item = (UIElement)list.ItemContainerGenerator.ContainerFromIndex(index);
            MouseButtonEventArgs down = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = Mouse.PreviewMouseDownEvent
            };
            item.RaiseEvent(down);
            if (!down.Handled)
            {
                item.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = Mouse.MouseDownEvent
                });
            }
            // ボタンを離した扱いにする(Upのイベントは本物のマウス位置を読むので使わない)
            list.ReleaseMouseCapture();
        }

        private static void AssertSelected(ListBox list, params int[] expected)
        {
            List<int> actual = WpfControlUtils.GetSelectedIndices(list).ToList();
            Assert.AreEqual(string.Join(",", expected), string.Join(",", actual), list.GetType().Name);
        }
    }
}
