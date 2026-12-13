// mfc_dark_theme.h : MFC/Win32 ダイアログのダークモード（C# 版は _Common/WinFormsDarkTheme.cs・_Common/Wpf/WpfDarkTheme.cs）
//
// ■ 使い方
//   1. ダイアログのメンバーに  mfc_dark_theme::DarkTheme dark_{ L"アプリ名" };
//   2. OnInitDialog の最後で    dark_.Attach(m_hWnd, true);   … true でシステムメニュー（左上）に「ダークモード」を足す
//   3. WindowProc を上書きして  if (dark_.HandleMessage(message, wParam, lParam, &result)) return result;
//                               result = 基底クラス::WindowProc(...); dark_.AfterMessage(message); return result;
//
// ■ しくみ
//   ・オン/オフは HKCU\Software\StandardTemplate\DarkMode の「アプリ名」(DWORD) に覚える（C# 版と同じ場所）。
//   ・タイトルバーは DWM、ポップアップメニューは uxtheme の SetPreferredAppMode(#135)/FlushMenuThemes(#136)。
//   ・背景・文字は WM_CTLCOLOR*、メニューバーは WM_UAHDRAWMENU/WM_UAHDRAWMENUITEM で塗る。
//   ・Unicode 版でない（コモンコントロール v6 を使わない）アプリはボタンが昔の描き方なので、
//     ダークの間だけボタンとエディットをサブクラス化して自前で塗る。ライトでは何もしない（今までどおりの見た目）。

#ifndef ESSENTIALS_CPPCOMMON_MFC_DARK_THEME_H_
#define ESSENTIALS_CPPCOMMON_MFC_DARK_THEME_H_

#include <windows.h>
#include <dwmapi.h>

#pragma comment(lib, "dwmapi.lib")

namespace mfc_dark_theme
{
	constexpr UINT kSysMenuIdDarkMode = 0x1020;	// 16の倍数かつ0xF000未満（C# 版と同じ番号）
	constexpr wchar_t kRegistryKeyPath[] = L"Software\\StandardTemplate\\DarkMode";

	constexpr COLORREF kWindowColor = RGB(0x20, 0x20, 0x20);
	constexpr COLORREF kTextColor = RGB(0xE6, 0xE6, 0xE6);
	constexpr COLORREF kTextDimColor = RGB(0x8C, 0x8C, 0x8C);
	constexpr COLORREF kInputColor = RGB(0x2A, 0x2A, 0x2A);
	constexpr COLORREF kControlColor = RGB(0x33, 0x33, 0x33);
	constexpr COLORREF kControlPressedColor = RGB(0x4D, 0x4D, 0x4D);
	constexpr COLORREF kBorderColor = RGB(0x5C, 0x5C, 0x5C);
	constexpr COLORREF kDefaultBorderColor = RGB(0x8C, 0x8C, 0x8C);
	constexpr COLORREF kMenuColor = RGB(0x2B, 0x2B, 0x2B);
	constexpr COLORREF kMenuHoverColor = RGB(0x3F, 0x4A, 0x57);

	namespace detail
	{
		// メニューバーを自前で描くための非公開メッセージと構造体（Windows 10 以降）
		constexpr UINT kWmUahDrawMenu = 0x0091;
		constexpr UINT kWmUahDrawMenuItem = 0x0092;

		struct UahMenu
		{
			HMENU hmenu;
			HDC hdc;
			DWORD flags;
		};

		union UahMenuItemMetrics
		{
			struct { DWORD cx; DWORD cy; } bar[2];
			struct { DWORD cx; DWORD cy; } popup[4];
		};

		struct UahMenuPopupMetrics
		{
			DWORD cx[4];
			DWORD update_max_widths : 2;
		};

		struct UahMenuItem
		{
			int position;
			UahMenuItemMetrics metrics;
			UahMenuPopupMetrics popup_metrics;
		};

		struct UahDrawMenuItem
		{
			DRAWITEMSTRUCT dis;
			UahMenu menu;
			UahMenuItem item;
		};

		constexpr wchar_t kOldProcProp[] = L"MfcDarkTheme.OldProc";

		// 塗りつぶし用のブラシ（アプリ終了まで使い回す）
		inline HBRUSH Brush(COLORREF color)
		{
			static HBRUSH window = CreateSolidBrush(kWindowColor);
			static HBRUSH input = CreateSolidBrush(kInputColor);
			static HBRUSH menu = CreateSolidBrush(kMenuColor);
			static HBRUSH menu_hover = CreateSolidBrush(kMenuHoverColor);
			switch (color)
			{
			case kWindowColor: return window;
			case kInputColor: return input;
			case kMenuColor: return menu;
			case kMenuHoverColor: return menu_hover;
			default: return nullptr;
			}
		}

		inline void FillSolid(HDC dc, const RECT& rect, COLORREF color)
		{
			const COLORREF old = SetBkColor(dc, color);
			ExtTextOutW(dc, 0, 0, ETO_OPAQUE, &rect, nullptr, 0, nullptr);
			SetBkColor(dc, old);
		}

		inline void FrameSolid(HDC dc, const RECT& rect, COLORREF color)
		{
			FillSolid(dc, RECT{ rect.left, rect.top, rect.right, rect.top + 1 }, color);
			FillSolid(dc, RECT{ rect.left, rect.bottom - 1, rect.right, rect.bottom }, color);
			FillSolid(dc, RECT{ rect.left, rect.top, rect.left + 1, rect.bottom }, color);
			FillSolid(dc, RECT{ rect.right - 1, rect.top, rect.right, rect.bottom }, color);
		}

		inline HFONT MenuFont()
		{
			static HFONT font = []()
			{
				NONCLIENTMETRICSW metrics = {};
				metrics.cbSize = sizeof(metrics);
				SystemParametersInfoW(SPI_GETNONCLIENTMETRICS, sizeof(metrics), &metrics, 0);
				return CreateFontIndirectW(&metrics.lfMenuFont);
			}();
			return font;
		}

		// 昔の描き方のボタンを暗く描く
		inline void PaintButton(HWND button, HDC dc)
		{
			RECT rect;
			GetClientRect(button, &rect);
			const LONG style = GetWindowLongW(button, GWL_STYLE);
			const bool is_default = (style & BS_TYPEMASK) == BS_DEFPUSHBUTTON;
			const bool pushed = (SendMessageW(button, BM_GETSTATE, 0, 0) & BST_PUSHED) != 0;
			const bool enabled = IsWindowEnabled(button) != FALSE;
			const bool focused = GetFocus() == button;
			const LRESULT ui_state = SendMessageW(button, WM_QUERYUISTATE, 0, 0);

			FillSolid(dc, rect, pushed ? kControlPressedColor : kControlColor);
			FrameSolid(dc, rect, (is_default || focused) ? kDefaultBorderColor : kBorderColor);

			wchar_t text[256] = {};
			GetWindowTextW(button, text, static_cast<int>(sizeof(text) / sizeof(text[0])));
			HFONT font = reinterpret_cast<HFONT>(SendMessageW(button, WM_GETFONT, 0, 0));
			HGDIOBJ old_font = (font != nullptr) ? SelectObject(dc, font) : nullptr;
			SetBkMode(dc, TRANSPARENT);
			SetTextColor(dc, enabled ? kTextColor : kTextDimColor);
			RECT text_rect = rect;
			if (pushed)
			{
				OffsetRect(&text_rect, 1, 1);
			}
			UINT format = DT_CENTER | DT_VCENTER | DT_SINGLELINE;
			if (ui_state & UISF_HIDEACCEL)
			{
				format |= DT_HIDEPREFIX;
			}
			DrawTextW(dc, text, -1, &text_rect, format);
			if (old_font != nullptr)
			{
				SelectObject(dc, old_font);
			}

			if (focused && !(ui_state & UISF_HIDEFOCUS))
			{
				RECT focus = rect;
				InflateRect(&focus, -3, -3);
				SetTextColor(dc, RGB(0, 0, 0));
				SetBkColor(dc, RGB(0xFF, 0xFF, 0xFF));
				DrawFocusRect(dc, &focus);
			}
		}

		// エディットの枠（立体の縁）を暗く描く
		inline void PaintEditFrame(HWND edit)
		{
			RECT window;
			GetWindowRect(edit, &window);
			RECT client;
			GetClientRect(edit, &client);
			MapWindowPoints(edit, nullptr, reinterpret_cast<POINT*>(&client), 2);
			OffsetRect(&client, -window.left, -window.top);
			OffsetRect(&window, -window.left, -window.top);
			if (EqualRect(&window, &client))
			{
				return;
			}
			HDC dc = GetWindowDC(edit);
			ExcludeClipRect(dc, client.left, client.top, client.right, client.bottom);
			FillSolid(dc, window, kInputColor);
			FrameSolid(dc, window, kBorderColor);
			ReleaseDC(edit, dc);
		}

		inline LRESULT CALLBACK ButtonProc(HWND button, UINT message, WPARAM wparam, LPARAM lparam)
		{
			WNDPROC old_proc = reinterpret_cast<WNDPROC>(GetPropW(button, kOldProcProp));
			switch (message)
			{
			case WM_PAINT:
			{
				PAINTSTRUCT paint;
				HDC dc = BeginPaint(button, &paint);
				PaintButton(button, dc);
				EndPaint(button, &paint);
				return 0;
			}
			case WM_PRINTCLIENT:
				PaintButton(button, reinterpret_cast<HDC>(wparam));
				return 0;
			case WM_ERASEBKGND:
				return 1;
			case WM_NCDESTROY:
				SetWindowLongPtrW(button, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(old_proc));
				RemovePropW(button, kOldProcProp);
				return CallWindowProcW(old_proc, button, message, wparam, lparam);
			case BM_SETSTATE:
			case BM_SETSTYLE:
			case WM_SETFOCUS:
			case WM_KILLFOCUS:
			case WM_ENABLE:
			case WM_SETTEXT:
			case WM_UPDATEUISTATE:
			case WM_LBUTTONDOWN:
			case WM_LBUTTONDBLCLK:
			case WM_LBUTTONUP:
			case WM_MOUSEMOVE:
			case WM_KEYDOWN:
			case WM_KEYUP:
			case WM_CAPTURECHANGED:
			{
				// 既定の処理は明るい色でその場で描いてしまうので、終わったらすぐ描き直す
				const LRESULT result = CallWindowProcW(old_proc, button, message, wparam, lparam);
				if (IsWindow(button))
				{
					RedrawWindow(button, nullptr, nullptr, RDW_INVALIDATE | RDW_UPDATENOW);
				}
				return result;
			}
			}
			return CallWindowProcW(old_proc, button, message, wparam, lparam);
		}

		inline LRESULT CALLBACK EditProc(HWND edit, UINT message, WPARAM wparam, LPARAM lparam)
		{
			WNDPROC old_proc = reinterpret_cast<WNDPROC>(GetPropW(edit, kOldProcProp));
			switch (message)
			{
			case WM_NCPAINT:
			{
				const LRESULT result = CallWindowProcW(old_proc, edit, message, wparam, lparam);
				PaintEditFrame(edit);
				return result;
			}
			case WM_NCDESTROY:
				SetWindowLongPtrW(edit, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(old_proc));
				RemovePropW(edit, kOldProcProp);
				return CallWindowProcW(old_proc, edit, message, wparam, lparam);
			}
			return CallWindowProcW(old_proc, edit, message, wparam, lparam);
		}

		inline void Subclass(HWND control, WNDPROC proc, bool enable)
		{
			const bool subclassed = GetPropW(control, kOldProcProp) != nullptr;
			if (enable && !subclassed)
			{
				SetPropW(control, kOldProcProp, reinterpret_cast<HANDLE>(GetWindowLongPtrW(control, GWLP_WNDPROC)));
				SetWindowLongPtrW(control, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(proc));
			}
			else if (!enable && subclassed)
			{
				SetWindowLongPtrW(control, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(GetPropW(control, kOldProcProp)));
				RemovePropW(control, kOldProcProp);
			}
		}

		struct ApplyContext
		{
			bool dark;
		};

		inline BOOL CALLBACK ApplyToChild(HWND child, LPARAM lparam)
		{
			const bool dark = reinterpret_cast<ApplyContext*>(lparam)->dark;
			wchar_t class_name[32] = {};
			GetClassNameW(child, class_name, static_cast<int>(sizeof(class_name) / sizeof(class_name[0])));
			if (lstrcmpiW(class_name, L"Button") == 0)
			{
				const LONG type = GetWindowLongW(child, GWL_STYLE) & BS_TYPEMASK;
				if (type == BS_PUSHBUTTON || type == BS_DEFPUSHBUTTON)
				{
					Subclass(child, ButtonProc, dark);
				}
			}
			else if (lstrcmpiW(class_name, L"Edit") == 0)
			{
				Subclass(child, EditProc, dark);
				SetWindowPos(child, nullptr, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
			}
			return TRUE;
		}

		// ポップアップメニューの色をアプリ全体で切り替える（uxtheme の非公開関数）
		inline void SetMenuMode(bool dark)
		{
			HMODULE uxtheme = GetModuleHandleW(L"uxtheme.dll");
			if (uxtheme == nullptr)
			{
				uxtheme = LoadLibraryExW(L"uxtheme.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
			}
			if (uxtheme == nullptr)
			{
				return;
			}
			using SetPreferredAppModeFn = int (WINAPI*)(int);
			using FlushMenuThemesFn = void (WINAPI*)();
			auto set_mode = reinterpret_cast<SetPreferredAppModeFn>(GetProcAddress(uxtheme, MAKEINTRESOURCEA(135)));
			auto flush = reinterpret_cast<FlushMenuThemesFn>(GetProcAddress(uxtheme, MAKEINTRESOURCEA(136)));
			if (set_mode != nullptr)
			{
				set_mode(dark ? 2 : 0);	// 2 = ForceDark, 0 = Default
			}
			if (flush != nullptr)
			{
				flush();
			}
		}

		inline void SetTitleBar(HWND hwnd, bool dark)
		{
			BOOL value = dark ? TRUE : FALSE;
			if (FAILED(DwmSetWindowAttribute(hwnd, 20, &value, sizeof(value))))	// DWMWA_USE_IMMERSIVE_DARK_MODE
			{
				DwmSetWindowAttribute(hwnd, 19, &value, sizeof(value));			// Windows 10 1809〜1909 の番号
			}
		}
	}

	inline bool ReadSetting(const wchar_t* app_name)
	{
		DWORD value = 0;
		DWORD size = sizeof(value);
		if (RegGetValueW(HKEY_CURRENT_USER, kRegistryKeyPath, app_name, RRF_RT_REG_DWORD, nullptr, &value, &size) != ERROR_SUCCESS)
		{
			return false;
		}
		return value != 0;
	}

	inline void WriteSetting(const wchar_t* app_name, bool dark)
	{
		const DWORD value = dark ? 1 : 0;
		RegSetKeyValueW(HKEY_CURRENT_USER, kRegistryKeyPath, app_name, REG_DWORD, &value, sizeof(value));
	}

	class DarkTheme
	{
	public:
		explicit DarkTheme(const wchar_t* app_name)
			: app_name_(app_name), hwnd_(nullptr), dark_(ReadSetting(app_name)), has_menu_item_(false)
		{
		}

		bool IsDark() const { return dark_; }

		// ダークのときの文字色（ライトでは既定の黒）
		COLORREF TextColor() const { return dark_ ? kTextColor : GetSysColor(COLOR_WINDOWTEXT); }

		// OnInitDialog から呼ぶ。add_menu なら左上のシステムメニューに「ダークモード」を足す
		void Attach(HWND hwnd, bool add_menu)
		{
			hwnd_ = hwnd;
			if (add_menu)
			{
				HMENU system_menu = GetSystemMenu(hwnd, FALSE);
				if (system_menu != nullptr)
				{
					const int count = GetMenuItemCount(system_menu);
					if (count > 0 && GetMenuItemID(system_menu, count - 1) == SC_CLOSE)
					{
						AppendMenuW(system_menu, MF_SEPARATOR, 0, nullptr);
					}
					AppendMenuW(system_menu, MF_STRING, kSysMenuIdDarkMode, L"ダークモード(&N)");
					has_menu_item_ = true;
				}
			}
			Apply();
		}

		void SetDark(bool dark)
		{
			dark_ = dark;
			WriteSetting(app_name_, dark);
			Apply();
		}

		// WindowProc から呼ぶ。処理したら true と結果を返す
		bool HandleMessage(UINT message, WPARAM wparam, LPARAM lparam, LRESULT* result)
		{
			if (message == WM_SYSCOMMAND && (wparam & 0xFFF0) == kSysMenuIdDarkMode)
			{
				SetDark(!dark_);
				*result = 0;
				return true;
			}
			if (!dark_)
			{
				return false;
			}
			switch (message)
			{
			case WM_CTLCOLORDLG:
			case WM_CTLCOLORBTN:
				*result = reinterpret_cast<LRESULT>(detail::Brush(kWindowColor));
				return true;
			case WM_CTLCOLORSTATIC:
			{
				HDC dc = reinterpret_cast<HDC>(wparam);
				SetTextColor(dc, IsWindowEnabled(reinterpret_cast<HWND>(lparam)) ? kTextColor : kTextDimColor);
				SetBkColor(dc, kWindowColor);
				*result = reinterpret_cast<LRESULT>(detail::Brush(kWindowColor));
				return true;
			}
			case WM_CTLCOLOREDIT:
			case WM_CTLCOLORLISTBOX:
			{
				HDC dc = reinterpret_cast<HDC>(wparam);
				SetTextColor(dc, kTextColor);
				SetBkColor(dc, kInputColor);
				*result = reinterpret_cast<LRESULT>(detail::Brush(kInputColor));
				return true;
			}
			case detail::kWmUahDrawMenu:
				*result = DrawMenuBarBackground(*reinterpret_cast<detail::UahMenu*>(lparam));
				return true;
			case detail::kWmUahDrawMenuItem:
				*result = DrawMenuBarItem(*reinterpret_cast<detail::UahDrawMenuItem*>(lparam));
				return true;
			}
			return false;
		}

		// WindowProc で基底クラスの処理を呼んだあとに呼ぶ
		void AfterMessage(UINT message)
		{
			if (dark_ && (message == WM_NCPAINT || message == WM_NCACTIVATE))
			{
				// メニューバーの下に残る白い線を塗りつぶす
				HideMenuBarLine();
			}
		}

	private:
		void Apply()
		{
			if (hwnd_ == nullptr)
			{
				return;
			}
			detail::SetMenuMode(dark_);
			detail::SetTitleBar(hwnd_, dark_);
			detail::ApplyContext context = { dark_ };
			EnumChildWindows(hwnd_, detail::ApplyToChild, reinterpret_cast<LPARAM>(&context));
			if (has_menu_item_)
			{
				CheckMenuItem(GetSystemMenu(hwnd_, FALSE), kSysMenuIdDarkMode, MF_BYCOMMAND | (dark_ ? MF_CHECKED : MF_UNCHECKED));
			}
			if (GetMenu(hwnd_) != nullptr)
			{
				DrawMenuBar(hwnd_);
			}
			RedrawWindow(hwnd_, nullptr, nullptr, RDW_INVALIDATE | RDW_ERASE | RDW_FRAME | RDW_ALLCHILDREN | RDW_UPDATENOW);
		}

		LRESULT DrawMenuBarBackground(const detail::UahMenu& menu)
		{
			MENUBARINFO info = {};
			info.cbSize = sizeof(info);
			if (!GetMenuBarInfo(hwnd_, OBJID_MENU, 0, &info))
			{
				return 0;
			}
			RECT window;
			GetWindowRect(hwnd_, &window);
			RECT bar = info.rcBar;
			OffsetRect(&bar, -window.left, -window.top);
			detail::FillSolid(menu.hdc, bar, kMenuColor);
			return 0;
		}

		LRESULT DrawMenuBarItem(const detail::UahDrawMenuItem& item)
		{
			wchar_t text[256] = {};
			MENUITEMINFOW info = {};
			info.cbSize = sizeof(info);
			info.fMask = MIIM_STRING;
			info.dwTypeData = text;
			info.cch = static_cast<UINT>(sizeof(text) / sizeof(text[0]) - 1);
			GetMenuItemInfoW(item.menu.hmenu, item.item.position, TRUE, &info);

			const UINT state = item.dis.itemState;
			const bool hot = (state & (ODS_HOTLIGHT | ODS_SELECTED)) != 0;
			const bool disabled = (state & (ODS_GRAYED | ODS_DISABLED)) != 0;
			detail::FillSolid(item.menu.hdc, item.dis.rcItem, hot ? kMenuHoverColor : kMenuColor);

			HDC dc = item.menu.hdc;
			HGDIOBJ old_font = SelectObject(dc, detail::MenuFont());
			SetBkMode(dc, TRANSPARENT);
			SetTextColor(dc, disabled ? kTextDimColor : kTextColor);
			UINT format = DT_CENTER | DT_SINGLELINE | DT_VCENTER;
			if (state & ODS_NOACCEL)
			{
				format |= DT_HIDEPREFIX;
			}
			RECT rect = item.dis.rcItem;
			DrawTextW(dc, text, -1, &rect, format);
			SelectObject(dc, old_font);
			return 0;
		}

		void HideMenuBarLine()
		{
			if (GetMenu(hwnd_) == nullptr)
			{
				return;
			}
			RECT client;
			GetClientRect(hwnd_, &client);
			MapWindowPoints(hwnd_, nullptr, reinterpret_cast<POINT*>(&client), 2);
			RECT window;
			GetWindowRect(hwnd_, &window);
			OffsetRect(&client, -window.left, -window.top);
			RECT line = client;
			line.bottom = line.top;
			line.top--;
			HDC dc = GetWindowDC(hwnd_);
			detail::FillSolid(dc, line, kMenuColor);
			ReleaseDC(hwnd_, dc);
		}

		const wchar_t* app_name_;
		HWND hwnd_;
		bool dark_;
		bool has_menu_item_;
	};
}

#endif  // ESSENTIALS_CPPCOMMON_MFC_DARK_THEME_H_
