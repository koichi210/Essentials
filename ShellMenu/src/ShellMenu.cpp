// ShellMenu: エクスプローラの右クリックメニュー(旧メニュー)に項目を足す、設定ファイル駆動のシェル拡張(IContextMenu)。
//
// 使い方: 呼びたい exe と同じフォルダに ShellMenu.dll と ShellMenu.json を置いて登録する(README.md)。
// レジストリに verb を書く方式は、複数選択が16個以上になるとメニューごと消える(エクスプローラの仕様)。
// COM のシェル拡張にすると、その上限が無い(WinRAR・WinMerge と同じ方式)。
//
// このDLLがやること: 選ばれたファイル・フォルダを集め、json の条件に合う項目を出し、選ばれたら exe を呼ぶ。
// 設定(CLSID・exe・項目)は DLL と同じフォルダの ShellMenu.json から読む。DLLの中には何も決め打ちしない。
#define WIN32_LEAN_AND_MEAN
#define UNICODE
#define _UNICODE
#include <windows.h>
#include <shellapi.h>
#include <shlobj.h>
#include <shlwapi.h>
#include <algorithm>
#include <memory>
#include <new>
#include <set>
#include <string>
#include <vector>

#pragma comment(lib, "shell32.lib")
#pragma comment(lib, "shlwapi.lib")
#pragma comment(lib, "user32.lib")
#pragma comment(lib, "gdi32.lib")
#pragma comment(lib, "advapi32.lib")
#pragma comment(lib, "ole32.lib")

static LONG g_objects = 0;
static LONG g_locks = 0;
static HMODULE g_module = nullptr;
static HBITMAP g_icon = nullptr;

// コマンドラインの長さの上限(32767文字)に収まるよう、このくらいで区切って複数回に分けて起動する
static const size_t kMaxCommandLine = 30000;

// ***********************************************************************************
// 小さな JSON パーサ(設定ファイル用。オブジェクト・配列・文字列・真偽値・null・数値だけ)

struct Json {
  enum Type { Null, Bool, Number, String, Array, Object } type = Null;
  bool b = false;
  std::wstring s;
  std::vector<Json> a;
  std::vector<std::pair<std::wstring, Json>> o;

  const Json* Get(const wchar_t* key) const {
    for (const auto& kv : o) {
      if (kv.first == key) return &kv.second;
    }
    return nullptr;
  }
  std::wstring Str(const wchar_t* key) const {
    const Json* v = Get(key);
    return (v && v->type == String) ? v->s : L"";
  }
  bool Flag(const wchar_t* key) const {
    const Json* v = Get(key);
    return v && v->type == Bool && v->b;
  }
};

class JsonParser {
 public:
  explicit JsonParser(const std::wstring& t) : t_(t) {}
  bool Parse(Json* out) {
    Skip();
    if (!Value(out, 0)) return false;
    Skip();
    return p_ == t_.size();
  }

 private:
  void Skip() {
    while (p_ < t_.size() && (t_[p_] == L' ' || t_[p_] == L'\t' || t_[p_] == L'\r' || t_[p_] == L'\n' || t_[p_] == 0xFEFF)) p_++;
  }
  bool Lit(const wchar_t* word) {
    size_t n = wcslen(word);
    if (t_.compare(p_, n, word) != 0) return false;
    p_ += n;
    return true;
  }
  bool Value(Json* v, int depth) {
    if (depth > 16 || p_ >= t_.size()) return false;
    wchar_t c = t_[p_];
    if (c == L'{') return Object(v, depth);
    if (c == L'[') return Array(v, depth);
    if (c == L'"') {
      v->type = Json::String;
      return Str(&v->s);
    }
    if (Lit(L"true")) { v->type = Json::Bool; v->b = true; return true; }
    if (Lit(L"false")) { v->type = Json::Bool; v->b = false; return true; }
    if (Lit(L"null")) { v->type = Json::Null; return true; }
    size_t start = p_;
    while (p_ < t_.size() && (iswdigit(t_[p_]) || t_[p_] == L'-' || t_[p_] == L'+' || t_[p_] == L'.' || t_[p_] == L'e' || t_[p_] == L'E')) p_++;
    if (p_ == start) return false;
    v->type = Json::Number;
    return true;
  }
  bool Str(std::wstring* out) {
    p_++;  // 開きの "
    out->clear();
    while (p_ < t_.size()) {
      wchar_t c = t_[p_++];
      if (c == L'"') return true;
      if (c != L'\\') { out->push_back(c); continue; }
      if (p_ >= t_.size()) return false;
      wchar_t e = t_[p_++];
      switch (e) {
        case L'n': out->push_back(L'\n'); break;
        case L't': out->push_back(L'\t'); break;
        case L'r': out->push_back(L'\r'); break;
        case L'b': out->push_back(L'\b'); break;
        case L'f': out->push_back(L'\f'); break;
        case L'u': {
          if (p_ + 4 > t_.size()) return false;
          out->push_back(static_cast<wchar_t>(wcstoul(t_.substr(p_, 4).c_str(), nullptr, 16)));
          p_ += 4;
          break;
        }
        default: out->push_back(e); break;  // \" \\ \/
      }
    }
    return false;
  }
  bool Array(Json* v, int depth) {
    v->type = Json::Array;
    p_++;
    Skip();
    if (p_ < t_.size() && t_[p_] == L']') { p_++; return true; }
    for (;;) {
      Json item;
      Skip();
      if (!Value(&item, depth + 1)) return false;
      v->a.push_back(std::move(item));
      Skip();
      if (p_ >= t_.size()) return false;
      if (t_[p_] == L',') { p_++; continue; }
      if (t_[p_] == L']') { p_++; return true; }
      return false;
    }
  }
  bool Object(Json* v, int depth) {
    v->type = Json::Object;
    p_++;
    Skip();
    if (p_ < t_.size() && t_[p_] == L'}') { p_++; return true; }
    for (;;) {
      Skip();
      if (p_ >= t_.size() || t_[p_] != L'"') return false;
      std::wstring key;
      if (!Str(&key)) return false;
      Skip();
      if (p_ >= t_.size() || t_[p_] != L':') return false;
      p_++;
      Skip();
      Json val;
      if (!Value(&val, depth + 1)) return false;
      v->o.emplace_back(std::move(key), std::move(val));
      Skip();
      if (p_ >= t_.size()) return false;
      if (t_[p_] == L',') { p_++; continue; }
      if (t_[p_] == L'}') { p_++; return true; }
      return false;
    }
  }

  const std::wstring& t_;
  size_t p_ = 0;
};

// ***********************************************************************************
// 設定(ShellMenu.json)

struct MenuItem {
  std::wstring text;
  std::wstring args;
  std::wstring exe;                  // 空なら Config::exe
  std::vector<std::wstring> target;  // "folder" / "file" / "any" / ".zip" のような拡張子
  bool each = false;                 // true なら、選んだ1つずつ別々に起動する
  bool separatorBefore = false;      // true なら、この項目の上に区切り線を入れる
  bool separatorAfter = false;       // true なら、この項目の下に区切り線を入れる
};

struct Config {
  std::wstring clsid;  // {GUID}
  std::wstring exe;    // 絶対パス
  std::wstring dir;    // json のあるフォルダ
  std::vector<MenuItem> items;
};

static std::wstring ModulePath() {
  wchar_t buf[MAX_PATH * 2] = {};
  GetModuleFileNameW(g_module, buf, MAX_PATH * 2);
  return buf;
}

static std::wstring ModuleDir() {
  std::wstring p = ModulePath();
  size_t slash = p.find_last_of(L'\\');
  return slash == std::wstring::npos ? L"" : p.substr(0, slash);
}

static std::wstring ResolvePath(const std::wstring& dir, const std::wstring& path) {
  if (path.empty()) return L"";
  if (!PathIsRelativeW(path.c_str())) return path;
  wchar_t out[MAX_PATH * 2] = {};
  std::wstring joined = dir + L"\\" + path;
  if (PathCanonicalizeW(out, joined.c_str())) return out;
  return joined;
}

static bool ReadFileUtf8(const std::wstring& path, std::wstring* out) {
  HANDLE h = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING, 0, nullptr);
  if (h == INVALID_HANDLE_VALUE) return false;
  LARGE_INTEGER size = {};
  GetFileSizeEx(h, &size);
  if (size.QuadPart > 1024 * 1024) { CloseHandle(h); return false; }  // 設定ファイルは小さい
  std::string bytes(static_cast<size_t>(size.QuadPart), '\0');
  DWORD read = 0;
  BOOL ok = bytes.empty() || ReadFile(h, &bytes[0], static_cast<DWORD>(bytes.size()), &read, nullptr);
  CloseHandle(h);
  if (!ok) return false;
  size_t skip = (bytes.size() >= 3 && static_cast<unsigned char>(bytes[0]) == 0xEF && static_cast<unsigned char>(bytes[1]) == 0xBB && static_cast<unsigned char>(bytes[2]) == 0xBF) ? 3 : 0;
  int n = MultiByteToWideChar(CP_UTF8, 0, bytes.data() + skip, static_cast<int>(bytes.size() - skip), nullptr, 0);
  out->assign(n, L'\0');
  if (n > 0) MultiByteToWideChar(CP_UTF8, 0, bytes.data() + skip, static_cast<int>(bytes.size() - skip), &(*out)[0], n);
  return true;
}

// DLL と同じフォルダの ShellMenu.json を読む。読めない・形が違うときは false
static bool LoadConfig(Config* cfg) {
  cfg->dir = ModuleDir();
  std::wstring text;
  if (!ReadFileUtf8(cfg->dir + L"\\ShellMenu.json", &text)) return false;
  Json root;
  if (!JsonParser(text).Parse(&root) || root.type != Json::Object) return false;

  cfg->clsid = root.Str(L"clsid");
  if (cfg->clsid.size() != 38 || cfg->clsid[0] != L'{') return false;
  cfg->exe = ResolvePath(cfg->dir, root.Str(L"exe"));

  const Json* items = root.Get(L"items");
  if (!items || items->type != Json::Array) return false;
  for (const Json& j : items->a) {
    if (j.type != Json::Object) continue;
    MenuItem item;
    item.text = j.Str(L"text");
    item.args = j.Str(L"args");
    item.exe = ResolvePath(cfg->dir, j.Str(L"exe"));
    item.each = j.Flag(L"each");
    item.separatorBefore = j.Flag(L"separatorBefore");
    item.separatorAfter = j.Flag(L"separatorAfter");
    const Json* target = j.Get(L"target");
    if (target && target->type == Json::String) {
      item.target.push_back(target->s);
    } else if (target && target->type == Json::Array) {
      for (const Json& t : target->a) {
        if (t.type == Json::String) item.target.push_back(t.s);
      }
    }
    if (item.text.empty() || item.target.empty()) continue;
    if (item.exe.empty()) item.exe = cfg->exe;
    if (item.exe.empty()) continue;
    cfg->items.push_back(std::move(item));
  }
  return !cfg->items.empty();
}

// ***********************************************************************************
// 対象の判定

static bool Matches(const MenuItem& item, const std::wstring& path, bool isDir) {
  const wchar_t* ext = PathFindExtensionW(path.c_str());
  for (const std::wstring& t : item.target) {
    if (t == L"any") return true;
    if (t == L"folder") { if (isDir) return true; continue; }
    if (t == L"file") { if (!isDir) return true; continue; }
    if (!isDir && !t.empty() && t[0] == L'.' && _wcsicmp(ext, t.c_str()) == 0) return true;
  }
  return false;
}

// ***********************************************************************************
// 登録(HKEY_CURRENT_USER だけ。管理者権限は要らない)

static std::wstring ClsidKey(const Config& cfg) { return L"Software\\Classes\\CLSID\\" + cfg.clsid; }

static std::wstring HandlerName(const Config& cfg) {
  std::wstring name = L"ShellMenu." + cfg.clsid.substr(1, cfg.clsid.size() - 2);
  return name;
}

// ハンドラを付ける場所(重複なし)。folder → Directory、拡張子 → SystemFileAssociations\.ext、file → *、any → AllFilesystemObjects
static std::vector<std::wstring> HandlerKeys(const Config& cfg) {
  std::set<std::wstring> bases;
  for (const MenuItem& item : cfg.items) {
    for (const std::wstring& t : item.target) {
      if (t == L"folder") bases.insert(L"Directory");
      else if (t == L"file") bases.insert(L"*");
      else if (t == L"any") bases.insert(L"AllFilesystemObjects");
      else if (!t.empty() && t[0] == L'.') bases.insert(L"SystemFileAssociations\\" + t);
    }
  }
  std::vector<std::wstring> keys;
  for (const std::wstring& b : bases) {
    keys.push_back(L"Software\\Classes\\" + b + L"\\shellex\\ContextMenuHandlers\\" + HandlerName(cfg));
  }
  return keys;
}

static bool SetDefault(const std::wstring& path, const std::wstring& value, const wchar_t* name = nullptr, const std::wstring* extra = nullptr) {
  HKEY key = nullptr;
  if (RegCreateKeyExW(HKEY_CURRENT_USER, path.c_str(), 0, nullptr, 0, KEY_SET_VALUE, nullptr, &key, nullptr) != ERROR_SUCCESS) return false;
  bool ok = RegSetValueExW(key, name, 0, REG_SZ, reinterpret_cast<const BYTE*>(value.c_str()), static_cast<DWORD>((value.size() + 1) * sizeof(wchar_t))) == ERROR_SUCCESS;
  if (ok && extra) {
    ok = RegSetValueExW(key, L"ThreadingModel", 0, REG_SZ, reinterpret_cast<const BYTE*>(extra->c_str()), static_cast<DWORD>((extra->size() + 1) * sizeof(wchar_t))) == ERROR_SUCCESS;
  }
  RegCloseKey(key);
  return ok;
}

static std::wstring GetDefault(const std::wstring& path) {
  wchar_t buf[MAX_PATH * 2] = {};
  DWORD size = sizeof(buf);
  if (RegGetValueW(HKEY_CURRENT_USER, path.c_str(), nullptr, RRF_RT_REG_SZ, nullptr, buf, &size) != ERROR_SUCCESS) return L"";
  return buf;
}

static void NotifyShell() { SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, nullptr, nullptr); }

extern "C" HRESULT STDAPICALLTYPE DllRegisterServer() {
  Config cfg;
  if (!LoadConfig(&cfg)) return E_FAIL;
  std::wstring name = L"ShellMenu (" + std::wstring(PathFindFileNameW(cfg.exe.c_str())) + L")";
  std::wstring apartment = L"Apartment";
  if (!SetDefault(ClsidKey(cfg), name)) return E_FAIL;
  if (!SetDefault(ClsidKey(cfg) + L"\\InprocServer32", ModulePath(), nullptr, &apartment)) return E_FAIL;
  for (const std::wstring& key : HandlerKeys(cfg)) {
    if (!SetDefault(key, cfg.clsid)) return E_FAIL;
  }
  NotifyShell();
  return S_OK;
}

extern "C" HRESULT STDAPICALLTYPE DllUnregisterServer() {
  Config cfg;
  if (!LoadConfig(&cfg)) return E_FAIL;
  for (const std::wstring& key : HandlerKeys(cfg)) {
    RegDeleteTreeW(HKEY_CURRENT_USER, key.c_str());
  }
  RegDeleteTreeW(HKEY_CURRENT_USER, ClsidKey(cfg).c_str());
  NotifyShell();
  return S_OK;
}

// この DLL・この json で登録済み(DLLの場所が一致し、ハンドラも揃っている)なら S_OK、そうでなければ S_FALSE
extern "C" HRESULT STDAPICALLTYPE ShellMenuIsRegistered() {
  Config cfg;
  if (!LoadConfig(&cfg)) return S_FALSE;
  if (_wcsicmp(GetDefault(ClsidKey(cfg) + L"\\InprocServer32").c_str(), ModulePath().c_str()) != 0) return S_FALSE;
  for (const std::wstring& key : HandlerKeys(cfg)) {
    if (_wcsicmp(GetDefault(key).c_str(), cfg.clsid.c_str()) != 0) return S_FALSE;
  }
  return S_OK;
}

// ***********************************************************************************
// メニュー

// メニューに出す小さなアイコン(exeのアイコン)。一度作ったら使い回す
static HBITMAP MenuIcon(const std::wstring& exe) {
  // 作れたものだけ使い回す。失敗(アイコン無しのexe)は記憶せず次回また取り直す
  // (後からexeにアイコンが付いても、エクスプローラを再起動せずに反映されるように)
  if (g_icon) return g_icon;
  HICON icon = nullptr;
  ExtractIconExW(exe.c_str(), 0, nullptr, &icon, 1);
  if (!icon) return nullptr;
  int cx = GetSystemMetrics(SM_CXSMICON), cy = GetSystemMetrics(SM_CYSMICON);
  BITMAPINFO bi = {};
  bi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
  bi.bmiHeader.biWidth = cx;
  bi.bmiHeader.biHeight = -cy;
  bi.bmiHeader.biPlanes = 1;
  bi.bmiHeader.biBitCount = 32;
  bi.bmiHeader.biCompression = BI_RGB;
  void* bits = nullptr;
  HDC dc = CreateCompatibleDC(nullptr);
  HBITMAP bmp = CreateDIBSection(dc, &bi, DIB_RGB_COLORS, &bits, nullptr, 0);
  if (bmp) {
    HGDIOBJ old = SelectObject(dc, bmp);
    DrawIconEx(dc, 0, 0, icon, cx, cy, 0, nullptr, DI_NORMAL);
    SelectObject(dc, old);
    g_icon = bmp;
  }
  DeleteDC(dc);
  DestroyIcon(icon);
  return g_icon;
}

static void Launch(const std::wstring& exe, const std::wstring& commandLine) {
  std::wstring cmd = commandLine;  // CreateProcess は書き換え可能なバッファを要求する
  STARTUPINFOW si = {};
  si.cb = sizeof(si);
  PROCESS_INFORMATION pi = {};
  if (CreateProcessW(exe.c_str(), &cmd[0], nullptr, nullptr, FALSE, 0, nullptr, nullptr, &si, &pi)) {
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
  }
}

static std::wstring QuotePath(const std::wstring& p) {
  std::wstring arg = L" \"" + p;
  if (!p.empty() && p.back() == L'\\') arg += L"\\";  // "C:\" が引用符をエスケープしないように
  arg += L"\"";
  return arg;
}

static void InsertSeparator(HMENU menu, UINT position) {
  MENUITEMINFOW sep = {};
  sep.cbSize = sizeof(sep);
  sep.fMask = MIIM_FTYPE;
  sep.fType = MFT_SEPARATOR;
  InsertMenuItemW(menu, position, TRUE, &sep);
}

class MenuExt : public IShellExtInit, public IContextMenu {
 public:
  MenuExt() : ref_(1) { InterlockedIncrement(&g_objects); }
  ~MenuExt() { InterlockedDecrement(&g_objects); }

  // IUnknown
  STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
    if (!ppv) return E_POINTER;
    if (riid == IID_IUnknown || riid == IID_IShellExtInit) {
      *ppv = static_cast<IShellExtInit*>(this);
    } else if (riid == IID_IContextMenu) {
      *ppv = static_cast<IContextMenu*>(this);
    } else {
      *ppv = nullptr;
      return E_NOINTERFACE;
    }
    AddRef();
    return S_OK;
  }
  STDMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&ref_); }
  STDMETHODIMP_(ULONG) Release() override {
    LONG n = InterlockedDecrement(&ref_);
    if (n == 0) delete this;
    return n;
  }

  // IShellExtInit: 選ばれているファイル・フォルダを集める
  STDMETHODIMP Initialize(PCIDLIST_ABSOLUTE, IDataObject* data, HKEY) override {
    if (!data) return E_INVALIDARG;
    FORMATETC fmt = {CF_HDROP, nullptr, DVASPECT_CONTENT, -1, TYMED_HGLOBAL};
    STGMEDIUM stg = {};
    if (FAILED(data->GetData(&fmt, &stg))) return E_INVALIDARG;
    HDROP drop = static_cast<HDROP>(GlobalLock(stg.hGlobal));
    if (drop) {
      UINT n = DragQueryFileW(drop, 0xFFFFFFFF, nullptr, 0);
      for (UINT i = 0; i < n; i++) {
        UINT len = DragQueryFileW(drop, i, nullptr, 0);
        std::wstring path(len + 1, L'\0');
        DragQueryFileW(drop, i, &path[0], len + 1);
        path.resize(len);
        DWORD attr = GetFileAttributesW(path.c_str());
        isDir_.push_back(attr != INVALID_FILE_ATTRIBUTES && (attr & FILE_ATTRIBUTE_DIRECTORY));
        paths_.push_back(path);
      }
      GlobalUnlock(stg.hGlobal);
    }
    ReleaseStgMedium(&stg);
    if (paths_.empty() || !LoadConfig(&cfg_)) return E_INVALIDARG;
    return S_OK;
  }

  // IContextMenu: 選んだものが全部、項目の対象に合うときだけその項目を出す(混ざっているときは出さない)
  STDMETHODIMP QueryContextMenu(HMENU menu, UINT index, UINT idFirst, UINT idLast, UINT flags) override {
    if (flags & CMF_DEFAULTONLY) return MAKE_HRESULT(SEVERITY_SUCCESS, FACILITY_NULL, 0);
    shown_.clear();
    for (size_t i = 0; i < cfg_.items.size(); i++) {
      bool all = true;
      for (size_t k = 0; k < paths_.size() && all; k++) all = Matches(cfg_.items[i], paths_[k], isDir_[k]);
      if (all) shown_.push_back(i);
    }
    if (shown_.empty() || idFirst + shown_.size() - 1 > idLast) return MAKE_HRESULT(SEVERITY_SUCCESS, FACILITY_NULL, 0);

    UINT position = index;
    for (size_t i = 0; i < shown_.size(); i++) {
      const MenuItem& item = cfg_.items[shown_[i]];
      if (item.separatorBefore) InsertSeparator(menu, position++);
      MENUITEMINFOW mii = {};
      mii.cbSize = sizeof(mii);
      mii.fMask = MIIM_STRING | MIIM_ID | MIIM_FTYPE | MIIM_STATE;
      mii.fType = MFT_STRING;
      mii.fState = MFS_ENABLED;
      mii.wID = idFirst + static_cast<UINT>(i);
      mii.dwTypeData = const_cast<LPWSTR>(item.text.c_str());
      HBITMAP icon = MenuIcon(item.exe);
      if (icon) {
        mii.fMask |= MIIM_BITMAP;
        mii.hbmpItem = icon;
      }
      InsertMenuItemW(menu, position++, TRUE, &mii);
      if (item.separatorAfter) InsertSeparator(menu, position++);
    }
    return MAKE_HRESULT(SEVERITY_SUCCESS, FACILITY_NULL, static_cast<USHORT>(shown_.size()));
  }

  STDMETHODIMP InvokeCommand(CMINVOKECOMMANDINFO* info) override {
    if (!info || HIWORD(info->lpVerb) != 0) return E_INVALIDARG;
    UINT id = LOWORD(info->lpVerb);
    if (id >= shown_.size()) return E_INVALIDARG;
    const MenuItem& item = cfg_.items[shown_[id]];

    std::wstring head = L"\"" + item.exe + L"\"";
    if (!item.args.empty()) head += L" " + item.args;

    if (item.each) {
      for (const std::wstring& p : paths_) Launch(item.exe, head + QuotePath(p));
      return S_OK;
    }
    std::wstring line = head;
    bool any = false;
    for (const std::wstring& p : paths_) {
      std::wstring arg = QuotePath(p);
      if (any && line.size() + arg.size() > kMaxCommandLine) {  // 長すぎるときは分けて起動する
        Launch(item.exe, line);
        line = head;
        any = false;
      }
      line += arg;
      any = true;
    }
    if (any) Launch(item.exe, line);
    return S_OK;
  }

  STDMETHODIMP GetCommandString(UINT_PTR, UINT, UINT*, CHAR*, UINT) override { return E_NOTIMPL; }

 private:
  LONG ref_;
  Config cfg_;
  std::vector<std::wstring> paths_;
  std::vector<bool> isDir_;
  std::vector<size_t> shown_;  // cfg_.items の中で、いま出している項目
};

class Factory : public IClassFactory {
 public:
  STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
    if (!ppv) return E_POINTER;
    if (riid == IID_IUnknown || riid == IID_IClassFactory) {
      *ppv = static_cast<IClassFactory*>(this);
      AddRef();
      return S_OK;
    }
    *ppv = nullptr;
    return E_NOINTERFACE;
  }
  STDMETHODIMP_(ULONG) AddRef() override { return 2; }  // static なので数えない
  STDMETHODIMP_(ULONG) Release() override { return 1; }
  STDMETHODIMP CreateInstance(IUnknown* outer, REFIID riid, void** ppv) override {
    if (outer) return CLASS_E_NOAGGREGATION;
    MenuExt* ext = new (std::nothrow) MenuExt();
    if (!ext) return E_OUTOFMEMORY;
    HRESULT hr = ext->QueryInterface(riid, ppv);
    ext->Release();
    return hr;
  }
  STDMETHODIMP LockServer(BOOL lock) override {
    if (lock) InterlockedIncrement(&g_locks); else InterlockedDecrement(&g_locks);
    return S_OK;
  }
};

static Factory g_factory;

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID) {
  if (reason == DLL_PROCESS_ATTACH) {
    g_module = module;
    DisableThreadLibraryCalls(module);
  }
  return TRUE;
}

// json の clsid と同じ番号で呼ばれたときだけ応える(同じフォルダの json が、この DLL の持ち主)
extern "C" HRESULT STDAPICALLTYPE DllGetClassObject(REFCLSID clsid, REFIID riid, void** ppv) {
  Config cfg;
  if (!LoadConfig(&cfg)) return CLASS_E_CLASSNOTAVAILABLE;
  CLSID mine = {};
  if (FAILED(CLSIDFromString(cfg.clsid.c_str(), &mine)) || clsid != mine) return CLASS_E_CLASSNOTAVAILABLE;
  return g_factory.QueryInterface(riid, ppv);
}

extern "C" HRESULT STDAPICALLTYPE DllCanUnloadNow() {
  return (g_objects == 0 && g_locks == 0) ? S_OK : S_FALSE;
}
