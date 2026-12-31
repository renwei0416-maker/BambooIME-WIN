#include "stdafx.h"
#include <RimeWithWeasel.h>
#include <StringAlgorithm.hpp>
#include <WeaselConstants.h>
#include <WeaselStyleColor.h>
#include <WeaselUtility.h>
#include <BambooAi.h>
#include <BambooAiHttp.h>
#include <BambooDiag.h>
#include <BambooInject.h>
#include <BambooPractice.h>
#include <BambooStats.h>
#include <shellapi.h>

#include <filesystem>
#include <algorithm>
#include <map>
#include <array>
#include <vector>
#include <regex>
#include <thread>
#include <chrono>
#include <rime_api.h>

#define TRANSPARENT_COLOR 0x00000000

using namespace weasel;

static RimeApi* rime_api;
WeaselSessionId _GenerateNewWeaselSessionId(SessionStatusMap sm, DWORD pid) {
  if (sm.empty())
    return (WeaselSessionId)(pid + 1);
  return (WeaselSessionId)(sm.rbegin()->first + 1);
}

int expand_ibus_modifier(int m) {
  return (m & 0xff) | ((m & 0xff00) << 16);
}

RimeWithWeaselHandler::RimeWithWeaselHandler(UI* ui)
    : m_ui(ui),
      m_active_session(0),
      m_disabled(true),
      m_current_dark_mode(false),
      m_global_ascii_mode(false),
      m_show_notifications_time(1200),
      _UpdateUICallback(NULL),
      _ActivationCallback(NULL) {
  LOG(INFO) << "constructing RimeWithWeaselHandler";
  m_ui->InServer() = true;
  rime_api = rime_get_api();
  assert(rime_api);
  m_pid = GetCurrentProcessId();
  uint16_t msbit = 0;
  for (auto i = 31; i >= 0; i--) {
    if (m_pid & (1 << i)) {
      msbit = i;
      break;
    }
  }
  m_pid = (m_pid << (31 - msbit));
  LOG(INFO) << "setting up Rime traits";
  _Setup();
  LOG(INFO) << "RimeWithWeaselHandler constructed";
}

RimeWithWeaselHandler::~RimeWithWeaselHandler() {
  _BambooInjectStop();
  m_show_notifications.clear();
  m_session_status_map.clear();
  m_app_options.clear();
}

bool add_session = false;
void _UpdateUIStyle(RimeConfig* config, UI* ui, bool initialize);
bool _UpdateUIStyleColor(RimeConfig* config,
                         UIStyle& style,
                         const std::string& color = std::string());
void _LoadAppOptions(RimeConfig* config, AppOptionsByAppName& app_options);

void _RefreshTrayIcon(const RimeSessionId session_id,
                      const std::function<void()> _UpdateUICallback) {
  // Dangerous, don't touch
  static char app_name[256] = {0};
  auto ret = rime_api->get_property(session_id, "client_app", app_name,
                                    sizeof(app_name) - 1);
  if (!ret || u8tow(app_name) == std::wstring(L"explorer.exe"))
    boost::thread th([=]() {
      ::Sleep(100);
      if (_UpdateUICallback)
        _UpdateUICallback();
    });
  else if (_UpdateUICallback)
    _UpdateUICallback();
}

void RimeWithWeaselHandler::_Setup() {
  RIME_STRUCT(RimeTraits, weasel_traits);
  std::string shared_dir = wtou8(WeaselSharedDataPath().wstring());
  std::string user_dir = wtou8(WeaselUserDataPath().wstring());
  weasel_traits.shared_data_dir = shared_dir.c_str();
  weasel_traits.user_data_dir = user_dir.c_str();
  weasel_traits.prebuilt_data_dir = weasel_traits.shared_data_dir;
  std::string distribution_name = wtou8(get_weasel_ime_name());
  weasel_traits.distribution_name = distribution_name.c_str();
  weasel_traits.distribution_code_name = WEASEL_CODE_NAME;
  weasel_traits.distribution_version = WEASEL_PRODUCT_VERSION;
  weasel_traits.app_name = "rime.weasel";
  std::string log_dir = WeaselLogPath().u8string();
  weasel_traits.log_dir = log_dir.c_str();
  rime_api->setup(&weasel_traits);
  rime_api->set_notification_handler(&RimeWithWeaselHandler::OnNotify, this);
}

void RimeWithWeaselHandler::Initialize() {
  m_disabled = _IsDeployerRunning();
  if (m_disabled) {
    return;
  }

  LOG(INFO) << "Initializing la rime.";
  LOG(INFO) << "calling rime_api->initialize";
  rime_api->initialize(NULL);
  WCHAR skipAutoDeploy[8] = {0};
  if (GetEnvironmentVariableW(L"BAMBOOIME_SKIP_AUTO_DEPLOY", skipAutoDeploy,
                              _countof(skipAutoDeploy)) > 0 &&
      skipAutoDeploy[0] == L'1') {
    LOG(INFO) << "skipping Rime maintenance for explicit wizard/install deployment";
  } else {
    LOG(INFO) << "starting Rime maintenance";
    if (rime_api->start_maintenance(/*full_check = */ False)) {
      m_disabled = true;
      LOG(INFO) << "waiting for Rime maintenance";
      rime_api->join_maintenance_thread();
    }
  }

  RimeConfig config = {NULL};
  if (rime_api->config_open("weasel", &config)) {
    if (m_ui) {
      _UpdateUIStyle(&config, m_ui, true);
      _UpdateShowNotifications(&config, true);
      m_current_dark_mode = IsUserDarkMode();
      if (m_current_dark_mode) {
        const int BUF_SIZE = 255;
        char buffer[BUF_SIZE + 1] = {0};
        if (rime_api->config_get_string(&config, "style/color_scheme_dark",
                                        buffer, BUF_SIZE)) {
          std::string color_name(buffer);
          _UpdateUIStyleColor(&config, m_ui->style(), color_name);
        }
      }
      m_base_style = m_ui->style();
      // Warm up UI resources with finalized style to avoid first-show latency.
      m_ui->Refresh();
      m_ui->Hide();
    }
    Bool global_ascii = false;
    if (rime_api->config_get_bool(&config, "global_ascii", &global_ascii))
      m_global_ascii_mode = !!global_ascii;
    if (!rime_api->config_get_int(&config, "show_notifications_time",
                                  &m_show_notifications_time))
      m_show_notifications_time = 1200;
    _LoadAppOptions(&config, m_app_options);
    rime_api->config_close(&config);
  }
  m_last_schema_id.clear();
}

void RimeWithWeaselHandler::Finalize() {
  _ResetBambooPhrase();
  _BambooInjectStop();
  _SetActiveSession(0);
  m_disabled = true;
  m_session_status_map.clear();
  LOG(INFO) << "Finalizing la rime.";
  rime_api->finalize();
}

DWORD RimeWithWeaselHandler::FindSession(WeaselSessionId ipc_id) {
  if (m_disabled)
    return 0;
  Bool found = rime_api->find_session(to_session_id(ipc_id));
  DLOG(INFO) << "Find session: session_id = " << to_session_id(ipc_id)
             << ", found = " << found;
  return found ? (ipc_id) : 0;
}

DWORD RimeWithWeaselHandler::AddSession(LPWSTR buffer, EatLine eat) {
  if (m_disabled) {
    DLOG(INFO) << "Trying to resume service.";
    EndMaintenance();
    if (m_disabled)
      return 0;
  }
  RimeSessionId session_id = (RimeSessionId)rime_api->create_session();
  if (m_global_ascii_mode) {
    for (const auto& pair : m_session_status_map) {
      if (pair.first) {
        rime_api->set_option(session_id, "ascii_mode",
                             !!pair.second.status.is_ascii_mode);
        break;
      }
    }
  }

  WeaselSessionId ipc_id =
      _GenerateNewWeaselSessionId(m_session_status_map, m_pid);
  DLOG(INFO) << "Add session: created session_id = " << session_id
             << ", ipc_id = " << ipc_id;
  SessionStatus& session_status = new_session_status(ipc_id);
  session_status.style = m_base_style;
  session_status.session_id = session_id;
  _ReadClientInfo(ipc_id, buffer);

  RIME_STRUCT(RimeStatus, status);
  if (rime_api->get_status(session_id, &status)) {
    std::string schema_id = status.schema_id;
    m_last_schema_id = schema_id;
    _LoadSchemaSpecificSettings(ipc_id, schema_id);
    _LoadAppInlinePreeditSet(ipc_id, true);
    _UpdateInlinePreeditStatus(ipc_id);
    _RefreshTrayIcon(session_id, _UpdateUICallback);
    session_status.status = status;
    session_status.__synced = false;
    rime_api->free_status(&status);
  }
  m_ui->style() = session_status.style;
  // show session's welcome message :-) if any
  if (eat) {
    _Respond(ipc_id, eat);
  }
  add_session = true;
  _UpdateUI(ipc_id);
  add_session = false;
  _SetActiveSession(ipc_id);
  return ipc_id;
}

DWORD RimeWithWeaselHandler::RemoveSession(WeaselSessionId ipc_id) {
  _ResetBambooPhrase();
  if (m_ui)
    m_ui->Hide();
  if (m_disabled)
    return 0;
  DLOG(INFO) << "Remove session: session_id = " << to_session_id(ipc_id);
  // TODO: force committing? otherwise current composition would be lost
  rime_api->destroy_session(to_session_id(ipc_id));
  m_session_status_map.erase(ipc_id);
  _SetActiveSession(0);
  return 0;
}

void RimeWithWeaselHandler::UpdateColorTheme(BOOL darkMode) {
  RimeConfig config = {NULL};
  if (rime_api->config_open("weasel", &config)) {
    if (m_ui) {
      _UpdateUIStyle(&config, m_ui, true);
      m_current_dark_mode = darkMode;
      if (darkMode) {
        const int BUF_SIZE = 255;
        char buffer[BUF_SIZE + 1] = {0};
        if (rime_api->config_get_string(&config, "style/color_scheme_dark",
                                        buffer, BUF_SIZE)) {
          std::string color_name(buffer);
          _UpdateUIStyleColor(&config, m_ui->style(), color_name);
        }
      }
      m_base_style = m_ui->style();
    }
    rime_api->config_close(&config);
  }

  for (auto& pair : m_session_status_map) {
    RIME_STRUCT(RimeStatus, status);
    if (rime_api->get_status(to_session_id(pair.first), &status)) {
      _LoadSchemaSpecificSettings(pair.first, std::string(status.schema_id));
      _LoadAppInlinePreeditSet(pair.first, true);
      _UpdateInlinePreeditStatus(pair.first);
      pair.second.status = status;
      pair.second.__synced = false;
      rime_api->free_status(&status);
    }
  }
  m_ui->style() = get_session_status(m_active_session).style;
}

BOOL RimeWithWeaselHandler::ProcessKeyEvent(KeyEvent keyEvent,
                                            WeaselSessionId ipc_id,
                                            EatLine eat) {
  DLOG(INFO) << "Process key event: keycode = " << keyEvent.keycode
             << ", mask = " << keyEvent.mask << ", ipc_id = " << ipc_id;
  if (m_disabled)
    return FALSE;
  RimeSessionId session_id = to_session_id(ipc_id);
  // BambooIME（n51）: 打字练习面板可见且练习开启时，字母 / Backspace / 空格 /
  // Enter 的按下事件先交给练习面板，不进入 Rime，也不触发候选窗。
  // 带 Ctrl/Alt/Win 等修饰的组合键、按键抬起、其他标点一律放行。
  // 面板打开时置位的 clear 请求在此（IPC 线程里）消费一次，清掉残留组合。
  if (bamboo::practice::PracticeGateActive()) {
    if (bamboo::practice::TakePracticeClearRequest()) {
      rime_api->clear_composition(session_id);
    }
    const unsigned mask = keyEvent.mask;
    if (!(mask & (ibus::RELEASE_MASK | ibus::CONTROL_MASK | ibus::ALT_MASK |
                  ibus::SUPER_MASK | ibus::META_MASK | ibus::LOCK_MASK))) {
      const unsigned code = keyEvent.keycode;
      wchar_t letter = 0;
      int special = bamboo::practice::kPracticeKeyNone;
      if (code >= 'a' && code <= 'z') {
        letter = static_cast<wchar_t>(code);
      } else if (code >= 'A' && code <= 'Z') {
        letter = static_cast<wchar_t>(code - 'A' + 'a');
      } else if (code == ibus::Keycode::BackSpace) {
        special = bamboo::practice::kPracticeKeyBackspace;
      } else if (code == ibus::Keycode::space) {
        special = bamboo::practice::kPracticeKeySpace;
      } else if (code == ibus::Keycode::Return) {
        special = bamboo::practice::kPracticeKeyEnter;
      }
      if ((letter || special != bamboo::practice::kPracticeKeyNone) &&
          bamboo::practice::InvokePracticeKeySink(letter, special)) {
        _Respond(ipc_id, eat);
        _UpdateUI(ipc_id);
        _SetActiveSession(ipc_id);
        return TRUE;
      }
    }
  }
  // BambooIME（n50）: 鼠标点了自定义短语后，TSF 会补发一个 VK_SELECT。
  // 这个事件由这里消费并下发上屏结果；自定义短语不经过 Rime 词库。
  // 如果补发的 Select 没来，下一次真实按键必须丢弃这笔待上屏文本，不能让
  // 它意外延迟到很久以后才触发。按键释放事件不算新的按键。
  if (m_bamboo_phrase.pending_commit &&
      keyEvent.keycode != ibus::Keycode::Select &&
      !(keyEvent.mask & ibus::RELEASE_MASK)) {
    m_bamboo_phrase.pending_commit = false;
    m_bamboo_phrase.pending_text.clear();
  }
  if (m_bamboo_phrase.pending_commit &&
      keyEvent.keycode == ibus::Keycode::Select) {
    _Respond(ipc_id, eat);
    _UpdateUI(ipc_id);
    _SetActiveSession(ipc_id);
    return TRUE;
  }
  // BambooIME（n50）: 自定义短语候选的上下移动 / 数字 / 空格 / 回车。
  // 只有实际显示着短语时才介入，普通 Rime 按键路径保持原样。
  if (_TryBambooPhraseKey(session_id, keyEvent, ipc_id)) {
    _Respond(ipc_id, eat);
    _UpdateUI(ipc_id);
    _SetActiveSession(ipc_id);
    return TRUE;
  }
  // BambooIME（n38）: 外语学习快捷码 wy; 与退出码 tc;。放在 AI 助手之前，
  // 保证 wy; 不会被任何已配置的旧 AI 触发码截走。
  if (_TryBambooGlossaryKey(session_id, keyEvent)) {
    _Respond(ipc_id, eat);
    _UpdateUI(ipc_id);
    _SetActiveSession(ipc_id);
    return TRUE;
  }
  // BambooIME（n16b）: AI 助手——组合键 / 触发码 / 双击发送键。命中时吞掉这一下。
  // n16j 起发送文字全在服务端取（账本拼句 / 注入线程读剪贴板），不再给 TSF 挂指令。
  if (_TryBambooAiKey(session_id, keyEvent)) {
    _Respond(ipc_id, eat);
    _UpdateUI(ipc_id);
    _SetActiveSession(ipc_id);
    return TRUE;
  }
  // BambooIME（n16c）: 快捷动作触发码。命中时清掉 pager，并把
  // bamboo.keys / bamboo.revert 指令挂给 _Respond 发给 TSF 执行。
  if (_TryBambooActionsKey(session_id, keyEvent)) {
    _Respond(ipc_id, eat);
    _UpdateUI(ipc_id);
    _SetActiveSession(ipc_id);
    return TRUE;
  }
  // BambooIME（n16a）: 输入回退触发码。命中时把 pager 清掉，改成下发
  // bamboo.revert 指令给 TSF 去做真正的文本删除。
  if (_TryBambooRevert(session_id, keyEvent)) {
    _Respond(ipc_id, eat);
    _UpdateUI(ipc_id);
    _SetActiveSession(ipc_id);
    return TRUE;
  }
  Bool handled = rime_api->process_key(session_id, keyEvent.keycode,
                                       expand_ibus_modifier(keyEvent.mask));
  // BambooIME n27: count only keys Rime actually accepted. Releases and
  // ctrl/alt/win shortcuts are filtered inside the statistics engine.
  weasel::bamboo::stats::GlobalEngine().RecordRimeKey(
      keyEvent.keycode, keyEvent.mask, !!handled);
  // vim_mode when keydown only
  if (!handled && !(keyEvent.mask & ibus::Modifier::RELEASE_MASK)) {
    bool isVimBackInCommandMode =
        (keyEvent.keycode == ibus::Keycode::Escape) ||
        ((keyEvent.mask & (1 << 2)) &&
         (keyEvent.keycode == ibus::Keycode::XK_c ||
          keyEvent.keycode == ibus::Keycode::XK_C ||
          keyEvent.keycode == ibus::Keycode::XK_bracketleft));
    if (isVimBackInCommandMode &&
        rime_api->get_option(session_id, "vim_mode") &&
        !rime_api->get_option(session_id, "ascii_mode")) {
      rime_api->set_option(session_id, "ascii_mode", True);
    }
  }
  _Respond(ipc_id, eat);
  _UpdateUI(ipc_id);
  _SetActiveSession(ipc_id);
  return (BOOL)handled;
}

void RimeWithWeaselHandler::CommitComposition(WeaselSessionId ipc_id) {
  DLOG(INFO) << "Commit composition: ipc_id = " << ipc_id;
  if (m_disabled)
    return;
  _ResetBambooPhrase();
  rime_api->commit_composition(to_session_id(ipc_id));
  _UpdateUI(ipc_id);
  _SetActiveSession(ipc_id);
}

void RimeWithWeaselHandler::ClearComposition(WeaselSessionId ipc_id) {
  DLOG(INFO) << "Clear composition: ipc_id = " << ipc_id;
  if (m_disabled)
    return;
  _ResetBambooPhrase();
  rime_api->clear_composition(to_session_id(ipc_id));
  _UpdateUI(ipc_id);
  _SetActiveSession(ipc_id);
}

void RimeWithWeaselHandler::SelectCandidateOnCurrentPage(
    size_t index,
    WeaselSessionId ipc_id) {
  DLOG(INFO) << "select candidate on current page, ipc_id = " << ipc_id
             << ", index = " << index;
  if (m_disabled)
    return;
  if (_SelectBambooCandidate(index, to_session_id(ipc_id)))
    return;
  rime_api->select_candidate_on_current_page(to_session_id(ipc_id), index);
}

bool RimeWithWeaselHandler::HighlightCandidateOnCurrentPage(
    size_t index,
    WeaselSessionId ipc_id,
    EatLine eat) {
  DLOG(INFO) << "highlight candidate on current page, ipc_id = " << ipc_id
             << ", index = " << index;
  if (m_bamboo_phrase.active &&
      index < m_bamboo_phrase.injected + m_bamboo_phrase.native) {
    m_bamboo_phrase.display_highlight = static_cast<int>(index);
    if (index >= m_bamboo_phrase.injected) {
      const size_t native_index = index - m_bamboo_phrase.injected;
      if (native_index >= m_bamboo_phrase.native_indices.size())
        return false;
      rime_api->highlight_candidate_on_current_page(
          to_session_id(ipc_id), m_bamboo_phrase.native_indices[native_index]);
    }
    _Respond(ipc_id, eat);
    _UpdateUI(ipc_id);
    return true;
  }
  bool res = rime_api->highlight_candidate_on_current_page(
      to_session_id(ipc_id), index);
  _Respond(ipc_id, eat);
  _UpdateUI(ipc_id);
  return res;
}

bool RimeWithWeaselHandler::ChangePage(bool backward,
                                       WeaselSessionId ipc_id,
                                       EatLine eat) {
  DLOG(INFO) << "change page, ipc_id = " << ipc_id
             << (backward ? "backward" : "foreward");
  bool res = rime_api->change_page(to_session_id(ipc_id), backward);
  _Respond(ipc_id, eat);
  _UpdateUI(ipc_id);
  return res;
}

void RimeWithWeaselHandler::FocusIn(DWORD client_caps, WeaselSessionId ipc_id) {
  DLOG(INFO) << "Focus in: ipc_id = " << ipc_id
             << ", client_caps = " << client_caps;
  if (m_disabled)
    return;
  _UpdateUI(ipc_id);
  _SetActiveSession(ipc_id);
}

void RimeWithWeaselHandler::FocusOut(DWORD param, WeaselSessionId ipc_id) {
  DLOG(INFO) << "Focus out: ipc_id = " << ipc_id;
  _ResetBambooPhrase();
  if (m_ui)
    m_ui->Hide();
  _SetActiveSession(0);
  if (!m_disabled && RIME_API_AVAILABLE(rime_api, cleanup_stale_sessions))
    rime_api->cleanup_stale_sessions();
}

void RimeWithWeaselHandler::UpdateInputPosition(RECT const& rc,
                                                WeaselSessionId ipc_id) {
  DLOG(INFO) << "Update input position: (" << rc.left << ", " << rc.top
             << "), ipc_id = " << ipc_id
             << ", m_active_session = " << m_active_session;
  if (m_ui)
    m_ui->UpdateInputPosition(rc);
  if (m_disabled)
    return;
  if (m_active_session != ipc_id) {
    _UpdateUI(ipc_id);
    _SetActiveSession(ipc_id);
  }
}

std::string RimeWithWeaselHandler::m_message_type;
std::string RimeWithWeaselHandler::m_message_value;
std::string RimeWithWeaselHandler::m_message_label;
std::string RimeWithWeaselHandler::m_option_name;
std::mutex RimeWithWeaselHandler::m_notifier_mutex;

void RimeWithWeaselHandler::OnNotify(void* context_object,
                                     uintptr_t session_id,
                                     const char* message_type,
                                     const char* message_value) {
  // may be running in a thread when deploying rime
  RimeWithWeaselHandler* self =
      reinterpret_cast<RimeWithWeaselHandler*>(context_object);
  if (!self || !message_type || !message_value)
    return;
  std::lock_guard<std::mutex> lock(m_notifier_mutex);
  m_message_type = message_type;
  m_message_value = message_value;
  if (RIME_API_AVAILABLE(rime_api, get_state_label) &&
      !strcmp(message_type, "option")) {
    Bool state = message_value[0] != '!';
    const char* option_name = message_value + !state;
    m_option_name = option_name;
    const char* state_label =
        rime_api->get_state_label(session_id, option_name, state);
    if (state_label) {
      m_message_label = std::string(state_label);
    }
  }
}

void RimeWithWeaselHandler::_ReadClientInfo(WeaselSessionId ipc_id,
                                            LPWSTR buffer) {
  std::string app_name;
  // parse request text
  wbufferstream bs(buffer, WEASEL_IPC_BUFFER_LENGTH);
  std::wstring line;
  while (bs.good()) {
    std::getline(bs, line);
    if (!bs.good())
      break;
    // file ends
    if (line == L".")
      break;
    const std::wstring kClientAppKey = L"session.client_app=";
    if (starts_with(line, kClientAppKey)) {
      std::wstring lwr = line;
      to_lower(lwr);
      app_name = wtou8(lwr.substr(kClientAppKey.length()));
    }
  }
  SessionStatus& session_status = get_session_status(ipc_id);
  RimeSessionId session_id = session_status.session_id;
  // set app specific options
  if (!app_name.empty()) {
    rime_api->set_property(session_id, "client_app", app_name.c_str());

    auto it = m_app_options.find(app_name);
    if (it != m_app_options.end()) {
      AppOptions& options(m_app_options[it->first]);
      for (const auto& pair : options) {
        DLOG(INFO) << "set app option: " << pair.first << " = " << pair.second;
        rime_api->set_option(session_id, pair.first.c_str(), Bool(pair.second));
      }
    }
  }
  // inline preedit
  bool inline_preedit = session_status.style.inline_preedit;
  rime_api->set_option(session_id, "inline_preedit", Bool(inline_preedit));
  // show soft cursor on weasel panel but not inline
  rime_api->set_option(session_id, "soft_cursor", Bool(!inline_preedit));
}

void RimeWithWeaselHandler::_GetCandidateInfo(CandidateInfo& cinfo,
                                              RimeContext& ctx) {
  cinfo.candies.resize(ctx.menu.num_candidates);
  cinfo.comments.resize(ctx.menu.num_candidates);
  cinfo.labels.resize(ctx.menu.num_candidates);
  for (int i = 0; i < ctx.menu.num_candidates; ++i) {
    cinfo.candies[i].str = escape_string(u8tow(ctx.menu.candidates[i].text));
    if (ctx.menu.candidates[i].comment) {
      cinfo.comments[i].str =
          escape_string(u8tow(ctx.menu.candidates[i].comment));
    }
    if (RIME_STRUCT_HAS_MEMBER(ctx, ctx.select_labels) && ctx.select_labels) {
      cinfo.labels[i].str = escape_string(u8tow(ctx.select_labels[i]));
    } else if (ctx.menu.select_keys) {
      cinfo.labels[i].str =
          escape_string(std::wstring(1, ctx.menu.select_keys[i]));
    } else {
      cinfo.labels[i].str = std::to_wstring((i + 1) % 10);
    }
  }
  cinfo.highlighted = ctx.menu.highlighted_candidate_index;
  cinfo.currentPage = ctx.menu.page_no;
  cinfo.is_last_page = ctx.menu.is_last_page;
}

void RimeWithWeaselHandler::_ResetBambooPhrase() {
  m_bamboo_phrase.active = false;
  m_bamboo_phrase.code.clear();
  m_bamboo_phrase.hits.clear();
  m_bamboo_phrase.injected = 0;
  m_bamboo_phrase.native = 0;
  m_bamboo_phrase.native_indices.clear();
  m_bamboo_phrase.display_highlight = 0;
  m_bamboo_phrase.last_native_highlight = -1;
  m_bamboo_phrase.signature.clear();
  m_bamboo_phrase.pending_commit = false;
  m_bamboo_phrase.pending_text.clear();
}

bool RimeWithWeaselHandler::_ApplyBambooPhraseCandidates(
    RimeContext& ctx,
    bool is_composing,
    weasel::CandidateInfo& cinfo,
    RimeSessionId session_id) {
  const bool enabled = m_bamboo_config.Get().phrase_enabled;
  if (!enabled || !is_composing || !ctx.composition.preedit ||
      !*ctx.composition.preedit) {
    _ResetBambooPhrase();
    return false;
  }
  // Match Rime's raw input, not the displayed preedit: schemas may rewrite the
  // preedit (双拼提示、形码提示等) even though the entered code is the same.
  std::wstring raw_input;
  if (RIME_API_AVAILABLE(rime_api, get_input)) {
    const char* raw_utf8 = rime_api->get_input(session_id);
    if (raw_utf8) raw_input = u8tow(raw_utf8);
  }
  if (raw_input.empty()) raw_input = u8tow(ctx.composition.preedit);
  const std::wstring code = bamboo::PhraseNormalizeCode(raw_input);
  if (code.empty()) {
    _ResetBambooPhrase();
    return false;
  }
  // Android only decorates the first candidate page.
  if (cinfo.currentPage != 0) {
    _ResetBambooPhrase();
    return false;
  }
  // Android: exact matches join the first page of native candidates; prefix
  // matches are only shown while the native first page is empty.
  std::vector<bamboo::PhraseHit> hits = m_bamboo_phrase_store.Lookup(
      code, cinfo.candies.empty());
  if (hits.empty()) {
    _ResetBambooPhrase();
    return false;
  }

  // Android drops native candidates whose text equals a matched custom phrase
  // and shows all matched phrases first. Keep a display→original Rime index map
  // so selection/highlighting still addresses the right native candidate.
  std::vector<weasel::Text> native_candies;
  std::vector<weasel::Text> native_comments;
  std::vector<size_t> native_indices;
  const int rime_highlight = cinfo.highlighted;
  std::vector<std::wstring> hit_texts;
  hit_texts.reserve(hits.size());
  for (size_t i = 0; i < hits.size(); ++i)
    hit_texts.push_back(escape_string(hits[i].text));
  for (size_t i = 0; i < cinfo.candies.size(); ++i) {
    if (std::find(hit_texts.begin(), hit_texts.end(), cinfo.candies[i].str) !=
        hit_texts.end())
      continue;
    native_candies.push_back(cinfo.candies[i]);
    native_comments.push_back(i < cinfo.comments.size() ? cinfo.comments[i]
                                                       : weasel::Text());
    native_indices.push_back(i);
  }
  const size_t native = native_candies.size();
  std::wstring signature = code;
  signature.push_back(L'\x1e');
  signature.append(std::to_wstring(cinfo.currentPage));
  signature.push_back(L'\x1f');
  signature.append(std::to_wstring(cinfo.is_last_page ? 1 : 0));
  for (size_t i = 0; i < hits.size(); ++i) {
    signature.push_back(L'\x1e');
    signature.append(hits[i].text);
    signature.push_back(L'\x1f');
    signature.append(hits[i].code);
    signature.push_back(L'\x1f');
    signature.append(std::to_wstring(hits[i].weight));
  }
  for (size_t i = 0; i < native_candies.size(); ++i) {
    signature.push_back(L'\x1f');
    signature.append(native_candies[i].str);
    signature.push_back(L'\x1e');
    signature.append(native_comments[i].str);
  }

  const bool same_list =
      m_bamboo_phrase.active && m_bamboo_phrase.signature == signature;
  const size_t total = hits.size() + native;
  int display_highlight = 0;
  if (same_list) {
    display_highlight = m_bamboo_phrase.display_highlight;
    if (rime_highlight != m_bamboo_phrase.last_native_highlight) {
      // Rime moved its own highlight (e.g. hardware arrows that reached Rime).
      // Map its original index back to the filtered display list.
      display_highlight = 0;
      for (size_t i = 0; i < native_indices.size(); ++i) {
        if (static_cast<int>(native_indices[i]) == rime_highlight) {
          display_highlight = static_cast<int>(hits.size() + i);
          break;
        }
      }
    }
  }
  if (display_highlight < 0) display_highlight = 0;
  if (static_cast<size_t>(display_highlight) >= total)
    display_highlight = static_cast<int>(total) - 1;

  weasel::CandidateInfo decorated;
  decorated.currentPage = cinfo.currentPage;
  decorated.totalPages = cinfo.totalPages;
  decorated.is_last_page = cinfo.is_last_page;
  decorated.highlighted = display_highlight;
  decorated.candies.reserve(total);
  decorated.comments.reserve(total);
  decorated.labels.reserve(total);
  for (size_t i = 0; i < hits.size(); ++i) {
    decorated.candies.emplace_back(escape_string(hits[i].text));
    decorated.comments.emplace_back(escape_string(std::wstring(L"自定")));
    decorated.labels.emplace_back(std::to_wstring((i + 1) % 10));
  }
  for (size_t i = 0; i < native_candies.size(); ++i) {
    decorated.candies.push_back(native_candies[i]);
    decorated.comments.push_back(native_comments[i]);
    decorated.labels.emplace_back(
        std::to_wstring((hits.size() + i + 1) % 10));
  }
  cinfo = std::move(decorated);
  m_bamboo_phrase.active = true;
  m_bamboo_phrase.code = code;
  m_bamboo_phrase.hits = std::move(hits);
  m_bamboo_phrase.injected = m_bamboo_phrase.hits.size();
  m_bamboo_phrase.native = native;
  m_bamboo_phrase.native_indices = std::move(native_indices);
  m_bamboo_phrase.display_highlight = display_highlight;
  m_bamboo_phrase.last_native_highlight = rime_highlight;
  m_bamboo_phrase.signature = std::move(signature);
  return true;
}

bool RimeWithWeaselHandler::_SelectBambooCandidate(size_t display_index,
                                                   RimeSessionId session_id) {
  if (!m_bamboo_phrase.active)
    return false;
  const size_t total = m_bamboo_phrase.injected + m_bamboo_phrase.native;
  if (display_index >= total)
    return false;
  if (display_index < m_bamboo_phrase.injected) {
    const std::wstring text = m_bamboo_phrase.hits[display_index].text;
    _ResetBambooPhrase();
    m_bamboo_phrase.pending_commit = true;
    m_bamboo_phrase.pending_text = text;
    rime_api->clear_composition(session_id);
    return true;
  }
  const size_t native_index = display_index - m_bamboo_phrase.injected;
  if (native_index >= m_bamboo_phrase.native_indices.size())
    return false;
  rime_api->select_candidate_on_current_page(
      session_id, m_bamboo_phrase.native_indices[native_index]);
  return true;
}

bool RimeWithWeaselHandler::_TryBambooPhraseKey(
    RimeSessionId session_id,
    const weasel::KeyEvent& keyEvent,
    WeaselSessionId ipc_id) {
  if (!m_bamboo_phrase.active || !m_bamboo_config.Get().phrase_enabled)
    return false;
  // Only plain keys. Leave Ctrl/Alt/Win shortcuts and key releases to the
  // existing Rime path.
  if ((keyEvent.mask & ~static_cast<UINT>(ibus::LOCK_MASK)) != 0)
    return false;
  const size_t total = m_bamboo_phrase.injected + m_bamboo_phrase.native;
  if (total == 0)
    return false;
  const UINT key = keyEvent.keycode;
  if (key == ibus::Keycode::Down || key == ibus::Keycode::Up) {
    int next = m_bamboo_phrase.display_highlight +
               (key == ibus::Keycode::Down ? 1 : -1);
    if (next < 0 || static_cast<size_t>(next) >= total)
      return false;
    m_bamboo_phrase.display_highlight = next;
    if (static_cast<size_t>(next) >= m_bamboo_phrase.injected) {
      const size_t native_index =
          static_cast<size_t>(next) - m_bamboo_phrase.injected;
      if (native_index >= m_bamboo_phrase.native_indices.size())
        return false;
      rime_api->highlight_candidate_on_current_page(
          session_id, m_bamboo_phrase.native_indices[native_index]);
    }
    (void)ipc_id;
    return true;
  }
  int digit = -1;
  if (key >= '1' && key <= '9') {
    digit = static_cast<int>(key - '1');
  } else if (key >= ibus::Keycode::KP_1 && key <= ibus::Keycode::KP_9) {
    digit = static_cast<int>(key - ibus::Keycode::KP_1);
  }
  if (digit >= 0) {
    if (static_cast<size_t>(digit) < total)
      return _SelectBambooCandidate(static_cast<size_t>(digit), session_id);
    return false;
  }
  if (key == ibus::Keycode::space || key == ibus::Keycode::Return ||
      key == ibus::Keycode::KP_Enter) {
    // Android only consumes space/Enter while a custom phrase is highlighted;
    // a highlighted native candidate goes through Rime's normal key handling.
    if (m_bamboo_phrase.display_highlight < 0 ||
        static_cast<size_t>(m_bamboo_phrase.display_highlight) >=
            m_bamboo_phrase.injected)
      return false;
    return _SelectBambooCandidate(static_cast<size_t>(
                                      m_bamboo_phrase.display_highlight),
                                  session_id);
  }
  return false;
}

void RimeWithWeaselHandler::StartMaintenance() {
  m_session_status_map.clear();
  Finalize();
  _UpdateUI(0);
}

void RimeWithWeaselHandler::EndMaintenance() {
  if (m_disabled) {
    Initialize();
    _UpdateUI(0);
  }
  m_session_status_map.clear();
}

void RimeWithWeaselHandler::SetOption(WeaselSessionId ipc_id,
                                      const std::string& opt,
                                      bool val) {
  // from no-session client, not actual typing session
  if (!ipc_id) {
    if (m_global_ascii_mode && opt == "ascii_mode") {
      for (auto& pair : m_session_status_map)
        rime_api->set_option(to_session_id(pair.first), "ascii_mode", val);
    } else {
      rime_api->set_option(to_session_id(m_active_session), opt.c_str(), val);
    }
  } else {
    rime_api->set_option(to_session_id(ipc_id), opt.c_str(), val);
  }
  // refresh UI (and tray icon) so the option change takes effect immediately,
  // e.g. when toggling ascii_mode from the TSF language bar
  _UpdateUI(ipc_id ? ipc_id : m_active_session);
}

void RimeWithWeaselHandler::OnUpdateUI(std::function<void()> const& cb) {
  _UpdateUICallback = cb;
}

void RimeWithWeaselHandler::OnActivationChanged(
    std::function<void(bool)> const& cb) {
  _ActivationCallback = cb;
}

void RimeWithWeaselHandler::_SetActiveSession(WeaselSessionId ipc_id) {
  if (m_active_session == ipc_id)
    return;
  m_active_session = ipc_id;
  if (_ActivationCallback)
    _ActivationCallback(ipc_id != 0);
}

bool RimeWithWeaselHandler::_IsDeployerRunning() {
  HANDLE hMutex = CreateMutex(NULL, TRUE, L"BambooIMEDeployerMutex");
  bool deployer_detected = hMutex && GetLastError() == ERROR_ALREADY_EXISTS;
  if (hMutex) {
    CloseHandle(hMutex);
  }
  return deployer_detected;
}

void RimeWithWeaselHandler::_UpdateUI(WeaselSessionId ipc_id) {
  // if m_ui nullptr, _UpdateUI meaningless
  if (!m_ui)
    return;

  Status& weasel_status = m_ui->status();
  Context weasel_context;

  RimeSessionId session_id = to_session_id(ipc_id);

  if (ipc_id == 0)
    weasel_status.disabled = m_disabled;

  _GetStatus(weasel_status, ipc_id, weasel_context);

  SessionStatus& session_status = get_session_status(ipc_id);
  if (rime_api->get_option(session_id, "inline_preedit"))
    session_status.style.client_caps |= INLINE_PREEDIT_CAPABLE;
  else
    session_status.style.client_caps &= ~INLINE_PREEDIT_CAPABLE;

  if (!_ShowMessage(weasel_context, weasel_status)) {
    m_ui->Hide();
    m_ui->Update(weasel_context, weasel_status);
  }

  _RefreshTrayIcon(session_id, _UpdateUICallback);

  {
    std::lock_guard<std::mutex> lock(m_notifier_mutex);
    m_message_type.clear();
    m_message_value.clear();
    m_message_label.clear();
    m_option_name.clear();
  }
}

void RimeWithWeaselHandler::_LoadSchemaSpecificSettings(
    WeaselSessionId ipc_id,
    const std::string& schema_id) {
  if (!m_ui)
    return;
  RimeConfig config;
  if (!rime_api->schema_open(schema_id.c_str(), &config))
    return;
  _UpdateShowNotifications(&config);
  m_ui->style() = m_base_style;
  _UpdateUIStyle(&config, m_ui, false);
  SessionStatus& session_status = get_session_status(ipc_id);
  session_status.style = m_ui->style();
  UIStyle& style = session_status.style;
  // load schema color style config
  const int BUF_SIZE = 255;
  char buffer[BUF_SIZE + 1] = {0};
  const auto update_color_scheme = [&]() {
    std::string color_name(buffer);
    RimeConfigIterator preset = {0};
    if (rime_api->config_begin_map(
            &preset, &config, ("preset_color_schemes/" + color_name).c_str())) {
      _UpdateUIStyleColor(&config, style, color_name);
      rime_api->config_end(&preset);
    } else {
      RimeConfig weaselconfig;
      if (rime_api->config_open("weasel", &weaselconfig)) {
        _UpdateUIStyleColor(&weaselconfig, style, color_name);
        rime_api->config_close(&weaselconfig);
      }
    }
  };
  const char* key =
      m_current_dark_mode ? "style/color_scheme_dark" : "style/color_scheme";
  if (rime_api->config_get_string(&config, key, buffer, BUF_SIZE))
    update_color_scheme();
  // load schema icon start
  {
    const auto load_icon = [](RimeConfig& config, const char* key1,
                              const char* key2) {
      const auto user_dir = WeaselUserDataPath();
      const auto shared_dir = WeaselSharedDataPath();
      const int BUF_SIZE = 255;
      char buffer[BUF_SIZE + 1] = {0};
      if (rime_api->config_get_string(&config, key1, buffer, BUF_SIZE) ||
          (key2 != NULL &&
           rime_api->config_get_string(&config, key2, buffer, BUF_SIZE))) {
        auto resource = u8tow(buffer);
        if (fs::is_regular_file(user_dir / resource))
          return (user_dir / resource).wstring();
        else if (fs::is_regular_file(shared_dir / resource))
          return (shared_dir / resource).wstring();
      }
      return std::wstring();
    };
    style.current_zhung_icon =
        load_icon(config, "schema/icon", "schema/zhung_icon");
    style.current_ascii_icon = load_icon(config, "schema/ascii_icon", NULL);
    style.current_full_icon = load_icon(config, "schema/full_icon", NULL);
    style.current_half_icon = load_icon(config, "schema/half_icon", NULL);
  }
  // load schema icon end
  rime_api->config_close(&config);
}

void RimeWithWeaselHandler::_LoadAppInlinePreeditSet(WeaselSessionId ipc_id,
                                                     bool ignore_app_name) {
  SessionStatus& session_status = get_session_status(ipc_id);
  RimeSessionId session_id = session_status.session_id;
  static char _app_name[50];
  rime_api->get_property(session_id, "client_app", _app_name,
                         sizeof(_app_name) - 1);
  std::string app_name(_app_name);
  if (!ignore_app_name && m_last_app_name == app_name)
    return;
  m_last_app_name = app_name;
  bool inline_preedit = session_status.style.inline_preedit;
  bool found = false;
  if (!app_name.empty()) {
    auto it = m_app_options.find(app_name);
    if (it != m_app_options.end()) {
      AppOptions& options(m_app_options[it->first]);
      for (const auto& pair : options) {
        if (pair.first == "inline_preedit") {
          rime_api->set_option(session_id, pair.first.c_str(),
                               Bool(pair.second));
          session_status.style.inline_preedit = Bool(pair.second);
          found = true;
          break;
        }
      }
    }
  }
  if (!found) {
    session_status.style.inline_preedit = m_base_style.inline_preedit;
    // load from schema.
    RIME_STRUCT(RimeStatus, status);
    if (rime_api->get_status(session_id, &status)) {
      std::string schema_id = status.schema_id;
      RimeConfig config;
      if (rime_api->schema_open(schema_id.c_str(), &config)) {
        Bool value = False;
        if (rime_api->config_get_bool(&config, "style/inline_preedit",
                                      &value)) {
          session_status.style.inline_preedit = value;
        }
        rime_api->config_close(&config);
      }
      rime_api->free_status(&status);
    }
  }
  if (session_status.style.inline_preedit != inline_preedit)
    _UpdateInlinePreeditStatus(ipc_id);
}

bool RimeWithWeaselHandler::_ShowMessage(Context& ctx, Status& status) {
  std::lock_guard<std::mutex> lock(m_notifier_mutex);
  if (m_message_type.empty() || m_message_value.empty())
    return m_ui->IsCountingDown();
  // show as auxiliary string
  std::wstring& tips(ctx.aux.str);
  bool show_icon = false;
  if (m_message_type == "deploy") {
    if (m_message_value == "start")
      if (GetThreadUILanguage() == MAKELANGID(LANG_ENGLISH, SUBLANG_ENGLISH_US))
        tips = L"Deploying RIME";
      else
        tips = L"正在部署 RIME";
    else if (m_message_value == "success")
      if (GetThreadUILanguage() == MAKELANGID(LANG_ENGLISH, SUBLANG_ENGLISH_US))
        tips = L"Deployed";
      else
        tips = L"部署完成";
    else if (m_message_value == "failure") {
      if (GetThreadUILanguage() ==
          MAKELANGID(LANG_CHINESE, SUBLANG_CHINESE_TRADITIONAL))
        tips = L"有錯誤，請查看日誌 %TEMP%\\BambooIME\\rime.weasel\\rime.weasel.*.INFO";
      else if (GetThreadUILanguage() ==
               MAKELANGID(LANG_CHINESE, SUBLANG_CHINESE_SIMPLIFIED))
        tips = L"有错误，请查看日志 %TEMP%\\BambooIME\\rime.weasel\\rime.weasel.*.INFO";
      else
        tips =
            L"There is an error, please check the logs "
            L"%TEMP%\\BambooIME\\rime.weasel\\rime.weasel.*.INFO";
    }
  } else if (m_message_type == "schema") {
    tips = /*L"【" + */ status.schema_name /* + L"】"*/;
  } else if (m_message_type == "option") {
    status.type = SCHEMA;
    if (m_message_value == "!ascii_mode") {
      show_icon = true;
    } else if (m_message_value == "ascii_mode") {
      show_icon = true;
    } else
      tips = u8tow(m_message_label);

    if (m_message_value == "full_shape" || m_message_value == "!full_shape")
      status.type = FULL_SHAPE;
  }
  auto counter = m_ui->IsCountingDown();
  if (!show_icon && counter)
    return counter;
  auto foption = m_show_notifications.find(m_option_name);
  auto falways = m_show_notifications.find("always");
  if ((!add_session && (foption != m_show_notifications.end() ||
                        falways != m_show_notifications.end())) ||
      m_message_type == "deploy") {
    m_ui->Update(ctx, status);
    // For icon-only notifications, status/context may be unchanged and Update()
    // can early-return; force a refresh before showing timeout tip.
    m_ui->Refresh();
    if (m_show_notifications_time)
      m_ui->ShowWithTimeout(m_show_notifications_time);
    return true;
  } else {
    return m_ui->IsCountingDown();
  }
}
inline std::string _GetLabelText(const std::vector<Text>& labels,
                                 int id,
                                 const wchar_t* format) {
  wchar_t buffer[128];
  swprintf_s<128>(buffer, format, labels.at(id).str.c_str());
  return wtou8(std::wstring(buffer));
}

bool RimeWithWeaselHandler::_Respond(WeaselSessionId ipc_id, EatLine eat) {
  std::wstring body;
  body.reserve(4096);
  std::vector<const char*> actions;
  actions.reserve(8);

  SessionStatus& session_status = get_session_status(ipc_id);
  RimeSessionId session_id = session_status.session_id;
  RIME_STRUCT(RimeCommit, commit);
  const bool has_rime_commit = rime_api->get_commit(session_id, &commit);
  std::string rime_commit_text;
  if (has_rime_commit) {
    if (commit.text) rime_commit_text = commit.text;
    // BambooIME（n16a）: 所有经由 Rime 上屏的文字（候选、空格、标点、原始
    // 输入提交等）都记进回退账本，只用于「输入回退」，不作为 AI 来源。
    {
      std::lock_guard<std::mutex> ledger_lock(m_bamboo_ledger_mutex);
      m_bamboo_ledger.Record(u8tow(rime_commit_text));
    }
    // Statistics need the active schema, which is not part of RimeCommit.
    // Query it before freeing the commit; a missing status is recorded as
    // "unknown" rather than dropping the committed characters.
    std::string stats_schema_id;
    std::string stats_schema_name;
    RIME_STRUCT(RimeStatus, stats_status);
    if (rime_api->get_status(session_id, &stats_status)) {
      if (stats_status.schema_id)
        stats_schema_id = stats_status.schema_id;
      if (stats_status.schema_name)
        stats_schema_name = stats_status.schema_name;
      rime_api->free_status(&stats_status);
    }
    weasel::bamboo::stats::GlobalEngine().RecordRimeCommit(
        rime_commit_text.c_str(), stats_schema_id, stats_schema_name);
    rime_api->free_commit(&commit);
  }
  // BambooIME（n50）: 自定义短语上屏。它与 RimeCommit 一样进入回退账本和
  // 输入统计，但文本不经过当前方案；两者同时出现时合并为一个 commit 指令。
  std::wstring phrase_commit;
  if (m_bamboo_phrase.pending_commit) {
    phrase_commit = m_bamboo_phrase.pending_text;
    m_bamboo_phrase.pending_commit = false;
    m_bamboo_phrase.pending_text.clear();
  }
  if (has_rime_commit || !phrase_commit.empty()) {
    actions.push_back("commit");
    body.append(L"commit=");
    if (has_rime_commit)
      body.append(escape_string(u8tow(rime_commit_text)));
    if (!phrase_commit.empty()) {
      body.append(escape_string(phrase_commit));
      {
        std::lock_guard<std::mutex> ledger_lock(m_bamboo_ledger_mutex);
        m_bamboo_ledger.Record(phrase_commit);
      }
      std::string stats_schema_id;
      std::string stats_schema_name;
      RIME_STRUCT(RimeStatus, stats_status);
      if (rime_api->get_status(session_id, &stats_status)) {
        if (stats_status.schema_id)
          stats_schema_id = stats_status.schema_id;
        if (stats_status.schema_name)
          stats_schema_name = stats_status.schema_name;
        rime_api->free_status(&stats_status);
      }
      const std::string phrase_utf8 = wtou8(phrase_commit);
      weasel::bamboo::stats::GlobalEngine().RecordRimeCommit(
          phrase_utf8.c_str(), stats_schema_id, stats_schema_name);
    }
    body.append(L"\n");
  }

  bool is_composing = false;
  RIME_STRUCT(RimeStatus, status);
  static const std::wstring Bool_wstring[] = {L"0", L"1"};
  if (rime_api->get_status(session_id, &status)) {
    is_composing = !!status.is_composing;
    actions.push_back("status");
    body.append(L"status.ascii_mode=")
        .append(Bool_wstring[!!status.is_ascii_mode])
        .append(L"\n")
        .append(L"status.composing=")
        .append(Bool_wstring[!!status.is_composing])
        .append(L"\n")
        .append(L"status.disabled=")
        .append(Bool_wstring[!!status.is_disabled])
        .append(L"\n")
        .append(L"status.full_shape=")
        .append(Bool_wstring[!!status.is_full_shape])
        .append(L"\n")
        .append(L"status.schema_id=")
        .append(status.schema_id ? u8tow(status.schema_id) : std::wstring())
        .append(L"\n");
    if (m_global_ascii_mode &&
        (session_status.status.is_ascii_mode != status.is_ascii_mode)) {
      for (auto& pair : m_session_status_map) {
        if (pair.first != ipc_id)
          rime_api->set_option(to_session_id(pair.first), "ascii_mode",
                               !!status.is_ascii_mode);
      }
    }
    session_status.status = status;
    rime_api->free_status(&status);
  }

  RIME_STRUCT(RimeContext, ctx);
  if (rime_api->get_context(session_id, &ctx)) {
    bool has_candidates = ctx.menu.num_candidates > 0;
    CandidateInfo cinfo;
    if (has_candidates) {
      _GetCandidateInfo(cinfo, ctx);
    }
    // Build the displayed candidate list first so inline preview and the
    // serialized candidate list always agree, including custom phrases.
    const bool has_phrase_candidates = _ApplyBambooPhraseCandidates(
        ctx, is_composing, cinfo, session_id);
    if (is_composing) {
      const auto& preedit = ctx.composition.preedit;
      const auto& start = ctx.composition.sel_start;
      const auto& end = ctx.composition.sel_end;
      const auto& cursor = ctx.composition.cursor_pos;
      static const auto u8towstring = [](const char* u8str, int len = 0) {
        return std::to_wstring(utf8towcslen(u8str, len));
      };
      actions.push_back("ctx");
      switch (session_status.style.preedit_type) {
        case UIStyle::PREVIEW: {
          if (ctx.commit_text_preview) {
            const char* first_utf8 = ctx.commit_text_preview;
            const size_t first_len = std::strlen(first_utf8);
            const std::wstring first_w = escape_string(u8tow(first_utf8));
            const std::wstring tmp = u8towstring(first_utf8, (int)first_len);
            body.append(L"ctx.preedit=")
                .append(first_w)
                .append(L"\n")
                .append(L"ctx.preedit.cursor=")
                .append(u8towstring(first_utf8, 0))
                .append(L",")
                .append(tmp)
                .append(L",")
                .append(tmp)
                .append(L"\n");
            break;
          }
          // no preview, fall back to composition
        }
        case UIStyle::COMPOSITION: {
          body.append(L"ctx.preedit=")
              .append(escape_string(u8tow(preedit)))
              .append(L"\n");
          if (start <= end) {
            body.append(L"ctx.preedit.cursor=")
                .append(u8towstring(preedit, start))
                .append(L",")
                .append(u8towstring(preedit, end))
                .append(L",")
                .append(u8towstring(preedit, cursor))
                .append(L"\n");
          }
          break;
        }
        case UIStyle::PREVIEW_ALL: {
          body.append(L"ctx.preedit=")
              .append(escape_string(u8tow(preedit)))
              .append(L"  [");
          auto label_valid = session_status.style.label_font_point > 0;
          auto comment_valid = session_status.style.comment_font_point > 0;
          const std::wstring mark_text_w =
              session_status.style.mark_text.empty()
                  ? std::wstring(L"*")
                  : session_status.style.mark_text;
          for (size_t i = 0; i < cinfo.candies.size(); i++) {
            std::wstring label_w;
            if (label_valid) {
              wchar_t buf_lbl[128];
              swprintf_s<128>(buf_lbl,
                              session_status.style.label_text_format.c_str(),
                              cinfo.labels.at(i).str.c_str());
              label_w = std::wstring(buf_lbl);
            }
            std::wstring comment_w =
                comment_valid ? cinfo.comments.at(i).str : std::wstring();
            std::wstring prefix_w =
                (static_cast<int>(i) != cinfo.highlighted)
                    ? std::wstring()
                    : mark_text_w;
            body.append(L" ")
                .append(prefix_w)
                .append(escape_string(label_w))
                .append(cinfo.candies.at(i).str)
                .append(L" ")
                .append(escape_string(comment_w));
          }
          body.append(L" ]\n");
          if (start <= end) {
            body.append(L"ctx.preedit.cursor=")
                .append(u8towstring(preedit, start))
                .append(L",")
                .append(u8towstring(preedit, end))
                .append(L",")
                .append(u8towstring(preedit, cursor))
                .append(L"\n");
          }
          break;
        }
      }
    }
    if (has_candidates || has_phrase_candidates) {
      std::wstringstream ss;
      boost::archive::text_woarchive oa(ss);

      oa << cinfo;

      auto s = ss.str();
      body.append(L"ctx.cand=").append(std::move(s)).append(L"\n");
    }
    rime_api->free_context(&ctx);
  }

  // configuration information
  actions.push_back("config");
  body.append(L"config.inline_preedit=")
      .append(std::to_wstring((int)session_status.style.inline_preedit))
      .append(L"\n");

  // style
  if (!session_status.__synced) {
    std::wstringstream ss;
    boost::archive::text_woarchive oa(ss);
    oa << session_status.style;

    actions.push_back("style");
    body.append(L"style=").append(ss.str()).append(L"\n");
    session_status.__synced = true;
  }

  // BambooIME（n16f）: 回退/删除类的 bamboo.revert 不再下发给 TSF——真机上 TSF 的
  // 文本编辑会话从未执行（诊断日志只有 server 的 result deleted=-1）。改由
  // _ScheduleBambooBackspace 在后台线程直接 SendInput(VK_BACK)。
// BambooIME（n16b）: 挂起的 AI 指令。n16j 起 AI 不再设置它（文字改在服务端取），
// 保留这段是为兼容其它仍可能挂起 bamboo.* 指令的路径。
  if (!m_bamboo_pending_ai.empty()) {
    actions.push_back("bamboo");
    body.append(m_bamboo_pending_ai);
  }
  // BambooIME（n16f）: bamboo.keys 同样改由服务端 _ScheduleBambooKeys 注入。

  // summarize: send header first to avoid vector head-insert cost
  std::wstring header;
  if (actions.empty()) {
    header = L"action=noop\n";
  } else {
    std::string actionList;
    actionList.reserve(64);
    for (size_t i = 0; i < actions.size(); ++i) {
      if (i > 0)
        actionList += ',';
      actionList += actions[i];
    }
    header = std::wstring(L"action=") + u8tow(actionList) + L"\n";
  }
  if (!eat(header))
    return false;

  body.append(L".\n");
  if (!eat(body))
    return false;
  m_bamboo_pending_ai.clear();

  return true;
}

// Blend foreground and background ARGB colors taking alpha into account.
// Returns an ABGR COLORREF with premultiplied alpha blended result.
static inline COLORREF blend_colors(COLORREF fcolor, COLORREF bcolor) {
  // Extract ARGB channels from both colors.
  BYTE fA = (fcolor >> 24) & 0xFF;
  BYTE fB = (fcolor >> 16) & 0xFF;
  BYTE fG = (fcolor >> 8) & 0xFF;
  BYTE fR = fcolor & 0xFF;
  BYTE bA = (bcolor >> 24) & 0xFF;
  BYTE bB = (bcolor >> 16) & 0xFF;
  BYTE bG = (bcolor >> 8) & 0xFF;
  BYTE bR = bcolor & 0xFF;
  // Convert alpha to [0,1]
  float fAlpha = fA / 255.0f;
  float bAlpha = bA / 255.0f;
  // Result alpha
  float retAlpha = fAlpha + (1 - fAlpha) * bAlpha;
  if (retAlpha <= 1e-6f) {
    // Fully transparent result — return background unchanged as fallback.
    return bcolor;
  }
  auto mix = [&](float fc, float bc) -> BYTE {
    return static_cast<BYTE>((fc * fAlpha + bc * bAlpha * (1 - fAlpha)) /
                             retAlpha);
  };
  BYTE retR = mix(fR, bR);
  BYTE retG = mix(fG, bG);
  BYTE retB = mix(fB, bB);
  BYTE outA = static_cast<BYTE>(retAlpha * 255.0f);
  return (static_cast<COLORREF>(outA) << 24) | (retB << 16) | (retG << 8) |
         retR;
}
// parse color value, with fallback value
static Bool _RimeGetColor(RimeConfig* config,
                          const std::string& key,
                          int& value,
                          const ColorFormat& fmt,
                          const unsigned int& fallback) {
  char color[256] = {0};
  if (!rime_api->config_get_string(config, key.c_str(), color, 256)) {
    value = fallback;
    return False;
  }
  unsigned int parsed = 0;
  if (!ParseColorValue(std::string(color), fmt, &parsed)) {
    value = fallback;
    return False;
  }
  value = static_cast<int>(parsed);
  return True;
}

template <typename T, size_t N>
using Array = std::array<std::pair<const char*, T>, N>;

// parset bool type configuration to T type value trueValue / falseValue
template <typename T>
void _RimeGetBool(RimeConfig* config,
                  const char* key,
                  bool cond,
                  T& value,
                  const T& trueValue = true,
                  const T& falseValue = false) {
  Bool tempb = False;
  if (rime_api->config_get_bool(config, key, &tempb) || cond)
    value = (!!tempb) ? trueValue : falseValue;
}
// parse string option to T type value, with fallback
template <typename T, size_t N>
void _RimeParseStringOptWithFallback(RimeConfig* config,
                                     const char* key,
                                     T& value,
                                     const Array<T, N>& arr,
                                     const T& fallback) {
  char str_buff[256] = {0};
  if (rime_api->config_get_string(config, key, str_buff, 255)) {
    for (size_t i = 0; i < N; ++i) {
      if (strcmp(arr[i].first, str_buff) == 0) {
        value = arr[i].second;
        return;
      }
    }
  }
  value = fallback;
}

template <typename T>
void _RimeGetIntStr(RimeConfig* config,
                    const char* key,
                    T& value,
                    const char* fb_key = nullptr,
                    const void* fb_value = nullptr,
                    const std::function<void(T&)>& func = nullptr) {
  if constexpr (std::is_same<T, int>::value) {
    if (!rime_api->config_get_int(config, key, &value) && fb_key != 0)
      rime_api->config_get_int(config, fb_key, &value);
  } else if constexpr (std::is_same<T, std::wstring>::value) {
    const int BUF_SIZE = 2047;
    char buffer[BUF_SIZE + 1] = {0};
    if (rime_api->config_get_string(config, key, buffer, BUF_SIZE) ||
        rime_api->config_get_string(config, fb_key, buffer, BUF_SIZE)) {
      value = u8tow(buffer);
    } else if (fb_value) {
      value = *(T*)fb_value;
    }
  }
  if (func)
    func(value);
}

// Helper to iterate a Rime map and invoke callback with key/path
static void ForEachRimeMap(
    RimeConfig* config,
    const std::string& path,
    const std::function<void(const char* key, const char* child_path)>& cb) {
  RimeConfigIterator iter;
  if (!rime_api->config_begin_map(&iter, config, path.c_str()))
    return;
  while (rime_api->config_next(&iter)) {
    cb(iter.key, iter.path);
  }
  rime_api->config_end(&iter);
}

// Helper to iterate a Rime list and invoke callback with item path
static void ForEachRimeList(
    RimeConfig* config,
    const std::string& path,
    const std::function<void(const char* item_path)>& cb) {
  RimeConfigIterator iter;
  if (!rime_api->config_begin_list(&iter, config, path.c_str()))
    return;
  while (rime_api->config_next(&iter)) {
    cb(iter.path);
  }
  rime_api->config_end(&iter);
}

void RimeWithWeaselHandler::_UpdateShowNotifications(RimeConfig* config,
                                                     bool initialize) {
  Bool show_notifications = true;
  if (initialize)
    m_show_notifications_base.clear();
  m_show_notifications.clear();

  if (rime_api->config_get_bool(config, "show_notifications",
                                &show_notifications)) {
    // config read as bool, for global all on or off
    if (show_notifications)
      m_show_notifications["always"] = true;
    if (initialize)
      m_show_notifications_base = m_show_notifications;
  } else {
    // read as list using helper
    ForEachRimeList(config, "show_notifications", [&](const char* item_path) {
      char buffer[256] = {0};
      if (rime_api->config_get_string(config, item_path, buffer, 256))
        m_show_notifications[std::string(buffer)] = true;
    });
    if (initialize)
      m_show_notifications_base = m_show_notifications;
    if (m_show_notifications.empty()) {
      // not configured, or incorrect type
      if (initialize)
        m_show_notifications_base["always"] = true;
      m_show_notifications = m_show_notifications_base;
    }
  }
}

// Load style parameters from `config` into `style`. When `initialize` is true,
// unset values are replaced with defaults; otherwise existing values are kept.
// A non-empty `color_scheme` selects that scheme instead of the active one.
void LoadWeaselUIStyle(RimeConfig* config,
                       UIStyle& style,
                       bool initialize,
                       const std::string& color_scheme) {
  if (!rime_api)
    rime_api = rime_get_api();
  if (!rime_api || !config)
    return;
  const std::function<void(std::wstring&)> rmspace = [](std::wstring& str) {
    str = std::regex_replace(str, std::wregex(L"\\s*(,|:|^|$)\\s*"), L"$1");
  };
  const std::function<void(int&)> _abs = [](int& value) { value = abs(value); };
  // get font faces
  _RimeGetIntStr(config, "style/font_face", style.font_face, 0, 0, rmspace);
  std::wstring* const pFallbackFontFace = initialize ? &style.font_face : NULL;
  _RimeGetIntStr(config, "style/label_font_face", style.label_font_face, 0,
                 pFallbackFontFace, rmspace);
  _RimeGetIntStr(config, "style/comment_font_face", style.comment_font_face, 0,
                 pFallbackFontFace, rmspace);
  // able to set label font/comment font empty, force fallback to font face.
  if (style.label_font_face.empty())
    style.label_font_face = style.font_face;
  if (style.comment_font_face.empty())
    style.comment_font_face = style.font_face;
  // get font points
  _RimeGetIntStr(config, "style/font_point", style.font_point);
  if (style.font_point <= 0)
    style.font_point = 12;
  _RimeGetIntStr(config, "style/label_font_point", style.label_font_point,
                 "style/font_point", 0, _abs);
  _RimeGetIntStr(config, "style/comment_font_point", style.comment_font_point,
                 "style/font_point", 0, _abs);
  _RimeGetIntStr(config, "style/candidate_abbreviate_length",
                 style.candidate_abbreviate_length, 0, 0, _abs);
  _RimeGetBool(config, "style/inline_preedit", initialize,
               style.inline_preedit);
  _RimeGetBool(config, "style/vertical_auto_reverse", initialize,
               style.vertical_auto_reverse);
  static constexpr Array<UIStyle::PreeditType, 3> _preeditArr = {
      {{"composition", UIStyle::COMPOSITION},
       {"preview", UIStyle::PREVIEW},
       {"preview_all", UIStyle::PREVIEW_ALL}}};
  _RimeParseStringOptWithFallback(config, "style/preedit_type",
                                  style.preedit_type, _preeditArr,
                                  style.preedit_type);
  static constexpr Array<UIStyle::AntiAliasMode, 5> _aliasModeArr = {
      {{"force_dword", UIStyle::FORCE_DWORD},
       {"cleartype", UIStyle::CLEARTYPE},
       {"grayscale", UIStyle::GRAYSCALE},
       {"aliased", UIStyle::ALIASED},
       {"default", UIStyle::DEFAULT}}};
  _RimeParseStringOptWithFallback(config, "style/antialias_mode",
                                  style.antialias_mode, _aliasModeArr,
                                  style.antialias_mode);
  static constexpr Array<UIStyle::HoverType, 3> _hoverTypeArr = {
      {{"none", UIStyle::HoverType::NONE},
       {"semi_hilite", UIStyle::HoverType::SEMI_HILITE},
       {"hilite", UIStyle::HoverType::HILITE}}};
  _RimeParseStringOptWithFallback(config, "style/hover_type", style.hover_type,
                                  _hoverTypeArr, style.hover_type);
  static constexpr Array<UIStyle::LayoutAlignType, 3> _alignType = {
      {{"top", UIStyle::ALIGN_TOP},
       {"center", UIStyle::ALIGN_CENTER},
       {"bottom", UIStyle::ALIGN_BOTTOM}}};
  _RimeParseStringOptWithFallback(config, "style/layout/align_type",
                                  style.align_type, _alignType,
                                  style.align_type);
  _RimeGetBool(config, "style/display_tray_icon", initialize,
               style.display_tray_icon);
  _RimeGetBool(config, "style/ascii_tip_follow_cursor", initialize,
               style.ascii_tip_follow_cursor);
  _RimeGetBool(config, "style/horizontal", initialize, style.layout_type,
               UIStyle::LAYOUT_HORIZONTAL, UIStyle::LAYOUT_VERTICAL);
  _RimeGetBool(config, "style/paging_on_scroll", initialize,
               style.paging_on_scroll);
  _RimeGetBool(config, "style/click_to_capture", initialize,
               style.click_to_capture, true, false);
  bool fullscreen = false;
  _RimeGetBool(config, "style/fullscreen", false, fullscreen);
  bool vertical_text = false;
  _RimeGetBool(config, "style/vertical_text", false, vertical_text);
  if (vertical_text) {
    if (fullscreen) {
      style.layout_type = UIStyle::LAYOUT_VERTICAL_TEXT_FULLSCREEN;
    } else {
      style.layout_type = UIStyle::LAYOUT_VERTICAL_TEXT;
    }
  } else {
    if (fullscreen) {
      style.layout_type = (style.layout_type == UIStyle::LAYOUT_HORIZONTAL)
                              ? UIStyle::LAYOUT_HORIZONTAL_FULLSCREEN
                              : UIStyle::LAYOUT_VERTICAL_FULLSCREEN;
    }
  }
  _RimeGetBool(config, "style/vertical_text_left_to_right", false,
               style.vertical_text_left_to_right);
  _RimeGetBool(config, "style/vertical_text_with_wrap", false,
               style.vertical_text_with_wrap);
  _RimeGetBool(config, "style/vertical_right_to_left", initialize,
               style.vertical_right_to_left);
  static constexpr Array<bool, 2> _text_orientation = {
      {{"horizontal", false}, {"vertical", true}}};
  bool _text_orientation_bool = false;
  _RimeParseStringOptWithFallback(config, "style/text_orientation",
                                  _text_orientation_bool, _text_orientation,
                                  _text_orientation_bool);
  if (_text_orientation_bool) {
    if (fullscreen) {
      style.layout_type = UIStyle::LAYOUT_VERTICAL_TEXT_FULLSCREEN;
    } else {
      style.layout_type = UIStyle::LAYOUT_VERTICAL_TEXT;
    }
  }
  _RimeGetIntStr(config, "style/label_format", style.label_text_format);
  _RimeGetIntStr(config, "style/mark_text", style.mark_text);
  _RimeGetIntStr(config, "style/layout/baseline", style.baseline, 0, 0, _abs);
  _RimeGetIntStr(config, "style/layout/linespacing", style.linespacing, 0, 0,
                 _abs);
  _RimeGetIntStr(config, "style/layout/min_width", style.min_width, 0, 0, _abs);
  _RimeGetIntStr(config, "style/layout/max_width", style.max_width, 0, 0, _abs);
  _RimeGetIntStr(config, "style/layout/min_height", style.min_height, 0, 0,
                 _abs);
  _RimeGetIntStr(config, "style/layout/max_height", style.max_height, 0, 0,
                 _abs);
  // layout (alternative to style/horizontal)
  static constexpr Array<UIStyle::LayoutType, 6> _layoutArr = {
      {{"vertical", UIStyle::LAYOUT_VERTICAL},
       {"horizontal", UIStyle::LAYOUT_HORIZONTAL},
       {"vertical_text", UIStyle::LAYOUT_VERTICAL_TEXT},
       {"vertical+fullscreen", UIStyle::LAYOUT_VERTICAL_FULLSCREEN},
       {"horizontal+fullscreen", UIStyle::LAYOUT_HORIZONTAL_FULLSCREEN},
       {"vertical_text+fullscreen", UIStyle::LAYOUT_VERTICAL_TEXT_FULLSCREEN}}};
  _RimeParseStringOptWithFallback(config, "style/layout/type",
                                  style.layout_type, _layoutArr,
                                  style.layout_type);
  // Keep fullscreen vertical-text mode stable even when layout/type is also
  // set. Otherwise layout/type can override the earlier
  // fullscreen+vertical_text combination and cause unintended column wrapping
  // behavior.
  if (fullscreen && (vertical_text || _text_orientation_bool)) {
    style.layout_type = UIStyle::LAYOUT_VERTICAL_TEXT_FULLSCREEN;
  }
  // disable max_width when full screen
  if (style.layout_type == UIStyle::LAYOUT_HORIZONTAL_FULLSCREEN ||
      style.layout_type == UIStyle::LAYOUT_VERTICAL_FULLSCREEN) {
    style.max_width = 0;
    style.inline_preedit = false;
  }
  _RimeGetIntStr(config, "style/layout/border", style.border,
                 "style/layout/border_width", 0, _abs);
  _RimeGetIntStr(config, "style/layout/margin_x", style.margin_x);
  _RimeGetIntStr(config, "style/layout/margin_y", style.margin_y);
  _RimeGetIntStr(config, "style/layout/spacing", style.spacing, 0, 0, _abs);
  _RimeGetIntStr(config, "style/layout/candidate_spacing",
                 style.candidate_spacing, 0, 0, _abs);
  _RimeGetIntStr(config, "style/layout/hilite_spacing", style.hilite_spacing, 0,
                 0, _abs);
  _RimeGetIntStr(config, "style/layout/hilite_padding_x",
                 style.hilite_padding_x, "style/layout/hilite_padding", 0,
                 _abs);
  _RimeGetIntStr(config, "style/layout/hilite_padding_y",
                 style.hilite_padding_y, "style/layout/hilite_padding", 0,
                 _abs);
  _RimeGetIntStr(config, "style/layout/shadow_radius", style.shadow_radius, 0,
                 0, _abs);
  _RimeGetIntStr(config, "style/layout/shadow_offset_x", style.shadow_offset_x);
  _RimeGetIntStr(config, "style/layout/shadow_offset_y", style.shadow_offset_y);
  // round_corner as alias of hilited_corner_radius
  _RimeGetIntStr(config, "style/layout/hilited_corner_radius",
                 style.round_corner, "style/layout/round_corner", 0, _abs);
  // corner_radius not set, fallback to round_corner
  _RimeGetIntStr(config, "style/layout/corner_radius", style.round_corner_ex,
                 "style/layout/round_corner", 0, _abs);
  // fix padding and spacing settings
  if (style.layout_type != UIStyle::LAYOUT_VERTICAL_TEXT) {
    // hilite_padding vs spacing
    // if hilite_padding over spacing, increase spacing
    style.spacing = max(style.spacing, style.hilite_padding_y * 2);
    // hilite_padding vs candidate_spacing
    if (style.layout_type == UIStyle::LAYOUT_VERTICAL_FULLSCREEN ||
        style.layout_type == UIStyle::LAYOUT_VERTICAL) {
      // vertical, if hilite_padding_y over candidate spacing,
      // increase candidate spacing
      style.candidate_spacing =
          max(style.candidate_spacing, style.hilite_padding_y * 2);
    } else {
      // horizontal, if hilite_padding_x over candidate
      // spacing, increase candidate spacing
      style.candidate_spacing =
          max(style.candidate_spacing, style.hilite_padding_x * 2);
    }
    // hilite_padding_x vs hilite_spacing
    if (!style.inline_preedit)
      style.hilite_spacing = max(style.hilite_spacing, style.hilite_padding_x);
  } else  // LAYOUT_VERTICAL_TEXT
  {
    // hilite_padding_x vs spacing
    // if hilite_padding over spacing, increase spacing
    style.spacing = max(style.spacing, style.hilite_padding_x * 2);
    // hilite_padding vs candidate_spacing
    // if hilite_padding_x over candidate
    // spacing, increase candidate spacing
    style.candidate_spacing =
        max(style.candidate_spacing, style.hilite_padding_x * 2);
    // vertical_text_with_wrap and hilite_padding_y over candidate_spacing
    if (style.vertical_text_with_wrap)
      style.candidate_spacing =
          max(style.candidate_spacing, style.hilite_padding_y * 2);
    // hilite_padding_y vs hilite_spacing
    if (!style.inline_preedit)
      style.hilite_spacing = max(style.hilite_spacing, style.hilite_padding_y);
  }
  if (style.layout_type == UIStyle::LAYOUT_VERTICAL_TEXT_FULLSCREEN) {
    style.max_height = 0;
  }
  // fix padding and margin settings
  int scale = style.margin_x < 0 ? -1 : 1;
  style.margin_x = scale * max(style.hilite_padding_x, abs(style.margin_x));
  scale = style.margin_y < 0 ? -1 : 1;
  style.margin_y = scale * max(style.hilite_padding_y, abs(style.margin_y));
  // get enhanced_position
  _RimeGetBool(config, "style/enhanced_position", initialize,
               style.enhanced_position, true, false);
  // get color scheme
  const int BUF_SIZE = 255;
  char buffer[BUF_SIZE + 1] = {0};
  if ((initialize && rime_api->config_get_string(config, "style/color_scheme",
                                                 buffer, BUF_SIZE)) ||
      !color_scheme.empty())
    _UpdateUIStyleColor(config, style, color_scheme);
}

static void _UpdateUIStyle(RimeConfig* config, UI* ui, bool initialize) {
  LoadWeaselUIStyle(config, ui->style(), initialize);
}
// load color configs to style, by "style/color_scheme" or specific scheme name
// "color" which is default empty
static bool _UpdateUIStyleColor(RimeConfig* config,
                                UIStyle& style,
                                const std::string& color) {
  if (!rime_api)
    rime_api = rime_get_api();
  if (!rime_api || !config)
    return false;
  const int BUF_SIZE = 255;
  char buffer[BUF_SIZE + 1] = {0};
  std::string color_mark = "style/color_scheme";
  // color scheme
  if (rime_api->config_get_string(config, color_mark.c_str(), buffer,
                                  BUF_SIZE) ||
      !color.empty()) {
    std::string prefix("preset_color_schemes/");
    prefix += (color.empty()) ? buffer : color;
    // define color format, default abgr if not set
    ColorFormat fmt = COLOR_ABGR;
    static constexpr Array<ColorFormat, 3> _colorFmt = {
        {{"argb", COLOR_ARGB}, {"rgba", COLOR_RGBA}, {"abgr", COLOR_ABGR}}};
    _RimeParseStringOptWithFallback(config, (prefix + "/color_format").c_str(),
                                    fmt, _colorFmt, COLOR_ABGR);
#define COLOR(key, value, fallback) \
  _RimeGetColor(config, (prefix + "/" + key), value, fmt, fallback)
    COLOR("back_color", style.back_color, 0xffffffff);
    COLOR("shadow_color", style.shadow_color, 0);
    COLOR("prevpage_color", style.prevpage_color, 0);
    COLOR("nextpage_color", style.nextpage_color, 0);
    COLOR("text_color", style.text_color, 0xff000000);
    COLOR("candidate_text_color", style.candidate_text_color, style.text_color);
    COLOR("candidate_back_color", style.candidate_back_color, 0);
    COLOR("border_color", style.border_color, style.text_color);
    COLOR("hilited_text_color", style.hilited_text_color, style.text_color);
    COLOR("hilited_back_color", style.hilited_back_color, style.back_color);
    COLOR("hilited_candidate_text_color", style.hilited_candidate_text_color,
          style.hilited_text_color);
    COLOR("hilited_candidate_back_color", style.hilited_candidate_back_color,
          style.hilited_back_color);
    COLOR("hilited_candidate_shadow_color",
          style.hilited_candidate_shadow_color, 0);
    COLOR("hilited_shadow_color", style.hilited_shadow_color, 0);
    COLOR("candidate_shadow_color", style.candidate_shadow_color, 0);
    COLOR("candidate_border_color", style.candidate_border_color, 0);
    COLOR("hilited_candidate_border_color",
          style.hilited_candidate_border_color, 0);
    COLOR("label_color", style.label_text_color,
          blend_colors(style.candidate_text_color, style.candidate_back_color));
    COLOR("hilited_label_color", style.hilited_label_text_color,
          blend_colors(style.hilited_candidate_text_color,
                       style.hilited_candidate_back_color));
    COLOR("comment_text_color", style.comment_text_color,
          style.label_text_color);
    COLOR("hilited_comment_text_color", style.hilited_comment_text_color,
          style.hilited_label_text_color);
    COLOR("hilited_mark_color", style.hilited_mark_color, 0);
#undef COLOR
    return true;
  }
  return false;
}
static void _LoadAppOptions(RimeConfig* config,
                            AppOptionsByAppName& app_options) {
  app_options.clear();
  ForEachRimeMap(
      config, "app_options", [&](const char* app_key, const char* app_path) {
        AppOptions& options(app_options[app_key]);
        ForEachRimeMap(
            config, app_path, [&](const char* opt_key, const char* opt_path) {
              Bool value = False;
              if (rime_api->config_get_bool(config, opt_path, &value)) {
                options[opt_key] = !!value;
              }
            });
      });
}

void RimeWithWeaselHandler::_GetStatus(Status& stat,
                                       WeaselSessionId ipc_id,
                                       Context& ctx) {
  SessionStatus& session_status = get_session_status(ipc_id);
  RimeSessionId session_id = session_status.session_id;
  RIME_STRUCT(RimeStatus, status);
  if (rime_api->get_status(session_id, &status)) {
    std::string schema_id = "";
    if (status.schema_id)
      schema_id = status.schema_id;
    stat.schema_name = u8tow(status.schema_name);
    stat.schema_id = u8tow(status.schema_id);
    stat.ascii_mode = !!status.is_ascii_mode;
    stat.ascii_punct = !!status.is_ascii_punct;
    stat.composing = !!status.is_composing;
    stat.disabled = !!status.is_disabled;
    stat.full_shape = !!status.is_full_shape;
    if (schema_id != m_last_schema_id) {
      session_status.__synced = false;
      m_last_schema_id = schema_id;
      weasel::bamboo::stats::GlobalEngine().MarkSchemaUsed(
          schema_id, status.schema_name ? status.schema_name : "");
      if (schema_id != ".default") {  // don't load for schema select menu
        bool inline_preedit = session_status.style.inline_preedit;
        _LoadSchemaSpecificSettings(ipc_id, schema_id);
        _LoadAppInlinePreeditSet(ipc_id, true);
        if (session_status.style.inline_preedit != inline_preedit)
          // in case of inline_preedit set in schema
          _UpdateInlinePreeditStatus(ipc_id);
        // refresh icon after schema changed
        _RefreshTrayIcon(session_id, _UpdateUICallback);
        m_ui->style() = session_status.style;
        if (m_show_notifications.find("schema") != m_show_notifications.end() &&
            m_show_notifications_time > 0) {
          ctx.aux.str = stat.schema_name;
          m_ui->Update(ctx, stat);
          m_ui->ShowWithTimeout(m_show_notifications_time);
        }
      }
    }
    rime_api->free_status(&status);
  }
}

void RimeWithWeaselHandler::_GetContext(Context& weasel_context,
                                        RimeSessionId session_id) {
  RIME_STRUCT(RimeContext, ctx);
  if (rime_api->get_context(session_id, &ctx)) {
    if (ctx.composition.length > 0) {
      weasel_context.preedit.str = u8tow(ctx.composition.preedit);
      if (ctx.composition.sel_start < ctx.composition.sel_end) {
        TextAttribute attr;
        attr.type = HIGHLIGHTED;
        attr.range.start =
            utf8towcslen(ctx.composition.preedit, ctx.composition.sel_start);
        attr.range.end =
            utf8towcslen(ctx.composition.preedit, ctx.composition.sel_end);

        weasel_context.preedit.attributes.push_back(attr);
      }
    }
    if (ctx.menu.num_candidates) {
      CandidateInfo& cinfo(weasel_context.cinfo);
      _GetCandidateInfo(cinfo, ctx);
    }
    rime_api->free_context(&ctx);
  }
}

void RimeWithWeaselHandler::_UpdateInlinePreeditStatus(WeaselSessionId ipc_id) {
  if (!m_ui)
    return;
  SessionStatus& session_status = get_session_status(ipc_id);
  RimeSessionId session_id = session_status.session_id;
  // set inline_preedit option
  bool inline_preedit = session_status.style.inline_preedit;
  rime_api->set_option(session_id, "inline_preedit", Bool(inline_preedit));
  // show soft cursor on weasel panel but not inline
  rime_api->set_option(session_id, "soft_cursor", Bool(!inline_preedit));
}

// ---------------------------------------------------------------------------
// BambooIME（n16a）: 输入回退的 server 侧逻辑
// ---------------------------------------------------------------------------

void RimeWithWeaselHandler::OnBambooNotice(
    std::function<void(const std::wstring&)> const& cb) {
  _BambooNoticeCallback = cb;
}

void RimeWithWeaselHandler::_BambooNotice(unsigned notice) {
  const wchar_t* text = weasel::bamboo::NoticeText(notice);
  if (!text || !text[0])
    return;
  LOG(INFO) << "bamboo notice: id=" << notice;
  if (_BambooNoticeCallback)
    _BambooNoticeCallback(std::wstring(text));
}

bool RimeWithWeaselHandler::_TryBambooRevert(RimeSessionId session_id,
                                             const weasel::KeyEvent& keyEvent) {
  // 只响应干净的按键（不带 Ctrl/Alt/Win 等组合与释放事件）；
  // 触发码的最后一个字符就是被键入的可打印 ASCII 字符本身。
  if (keyEvent.mask & (ibus::Modifier::RELEASE_MASK |
                       ibus::Modifier::CONTROL_MASK |
                       ibus::Modifier::ALT_MASK |
                       ibus::Modifier::SUPER_MASK |
                       ibus::Modifier::META_MASK |
                       ibus::Modifier::LOCK_MASK))
    return false;
  if (keyEvent.keycode < 0x21 || keyEvent.keycode > 0x7e)
    return false;
  const weasel::bamboo::ExtConfig& cfg = m_bamboo_config.Get();
  if (!cfg.revert_enabled || cfg.revert_triggers.empty())
    return false;
  if (!RIME_API_AVAILABLE(rime_api, get_input))
    return false;
  const char* raw_utf8 = rime_api->get_input(session_id);
  if (!raw_utf8 || !raw_utf8[0])
    return false;
  std::wstring raw = u8tow(raw_utf8);
  if (raw.empty())
    return false;
  if (!weasel::bamboo::MatchRevertTrigger(cfg, raw,
                                          static_cast<wchar_t>(keyEvent.keycode)))
    return false;

  // 命中触发码：丢掉 Rime 的原始输入，不再让这个键进入 pager。
  rime_api->clear_composition(session_id);
  LOG(INFO) << "bamboo revert trigger matched, raw units=" << raw.size();
  weasel::bamboo::DiagLog(L"revert: trigger matched raw_units=" +
                          std::to_wstring(raw.size()) + L" typed=0x" +
                          std::to_wstring(keyEvent.keycode));

  int code_points = 0;
  int ledger_size = 0;
  {
    std::lock_guard<std::mutex> ledger_lock(m_bamboo_ledger_mutex);
    std::wstring expected;
    if (m_bamboo_ledger.PeekTail(cfg.revert_max_code_points, &expected,
                                 &code_points) &&
        expected.empty())
      code_points = 0;
    ledger_size = m_bamboo_ledger.Size();
  }
  if (code_points > 0) {
    // n16f：不再把 bamboo.revert 交给 TSF（真机上从未执行），改由服务端
    // 后台线程直接 SendInput(VK_BACK) 退格，做法与 rime-actions 一致。
    weasel::bamboo::DiagLog(L"revert: schedule code_points=" +
                            std::to_wstring(code_points) + L" ledger=" +
                            std::to_wstring(ledger_size));
    _ScheduleBambooBackspace(code_points);
  } else {
    _BambooNotice(weasel::bamboo::kNoticeNothingToRevert);
    weasel::bamboo::DiagLog(L"revert: nothing to revert ledger=" +
                            std::to_wstring(ledger_size));
  }
  return true;
}

void RimeWithWeaselHandler::BambooRevertResult(int deleted,
                                               WeaselSessionId ipc_id) {
  LOG(INFO) << "bamboo revert result: deleted=" << deleted
            << ", ipc_id=" << ipc_id;
  std::lock_guard<std::mutex> ledger_lock(m_bamboo_ledger_mutex);
  weasel::bamboo::DiagLog(L"revert: result deleted=" +
                          std::to_wstring(deleted) + L" ledger_before=" +
                          std::to_wstring(m_bamboo_ledger.Size()));
  if (deleted > 0) {
    m_bamboo_ledger.Consume(deleted);
  }
  // n16e：光标处内容对不上（deleted<0）只提示「光标处内容已变化，未执行回退」，
  // 不再清空账本——清账本会让用户紧接着再试时永远得到「没有可回退的内容」。
  weasel::bamboo::DiagLog(L"revert: ledger_after=" +
                          std::to_wstring(m_bamboo_ledger.Size()));
}

void RimeWithWeaselHandler::BambooNotice(DWORD notice, WeaselSessionId ipc_id) {
  (void)ipc_id;
  _BambooNotice(static_cast<unsigned>(notice));
}

void RimeWithWeaselHandler::BambooRecord(LPWSTR buffer, DWORD kind) {
  if (!buffer)
    return;
  std::wstring text(buffer);
  if (!text.empty()) {
    // n45：原样记账，不做 CRLF 归一（宿主文档里 \n 就是 1 个单元；n44 的
    // CRLF 归一每个换行多算 1 个，多行词条会多删）。此前少 6 个字符是
    // PipeChannel 正文偏移造成，已在通道层修正，buffer 即完整上屏文本。
    std::lock_guard<std::mutex> ledger_lock(m_bamboo_ledger_mutex);
    m_bamboo_ledger.Record(text);
    LOG(INFO) << "bamboo external record: kind=" << kind
              << " units=" << text.size();
    if (kind == WEASEL_IPC_BAMBOO_RECORD_VOICE)
      weasel::bamboo::stats::GlobalEngine().RecordVoice(text);
  }
}

// ---------------------------------------------------------------------------
// BambooIME（n16f）: 服务端 SendInput 注入（后台线程）
// ---------------------------------------------------------------------------
// 真机诊断（n16e 的 bamboo-diag.log）：服务端命中触发码下发了 bamboo.revert，
// TSF 侧一条日志都没有，只有 server 的 result deleted=-1。所以 n16f 照
// rime-actions 的做法：由 WeaselServer 后台线程等界面把 composition 清掉后，
// 直接 SendInput(VK_BACK) 退格 / 按键序列（rime-actions actions.c：
// FIRE_DELAY_MS 80、BATCH_SIZE 8、BATCH_GAP_MS 5，且只在后台线程发键）。
// 注意：SendInput 会被 UIPI 挡住（目标窗口以管理员身份运行时收不到）。
// ---------------------------------------------------------------------------

namespace {

void AppendInjectKeyEvent(std::vector<INPUT>* events, unsigned vk, bool up) {
  INPUT in = {};
  in.type = INPUT_KEYBOARD;
  in.ki.wVk = static_cast<WORD>(vk);
  in.ki.dwFlags = up ? KEYEVENTF_KEYUP : 0;
  events->push_back(in);
}

// 按 rime-actions 的批次发退格：每批 ≤ kInjectBackspaceBatch 个 down/up 对，
// 批间 Sleep(kInjectBatchGapMs)。返回真正发出的退格个数；某批没发齐就停手，
// 这一批不计入。只在后台线程调用（绝不在触发键的处理路径里发键）。
int InjectBackspaces(int count) {
  const std::vector<int> batches = weasel::bamboo::PlanBackspaceBatches(count);
  int done = 0;
  for (size_t b = 0; b < batches.size(); ++b) {
    std::vector<INPUT> events;
    events.reserve(static_cast<size_t>(batches[b]) * 2);
    for (int i = 0; i < batches[b]; ++i) {
      AppendInjectKeyEvent(&events, VK_BACK, false);
      AppendInjectKeyEvent(&events, VK_BACK, true);
    }
    const UINT want = static_cast<UINT>(events.size());
    const UINT sent = ::SendInput(want, events.data(), sizeof(INPUT));
    if (sent != want)
      break;
    done += batches[b];
    if (b + 1 < batches.size())
      ::Sleep(weasel::bamboo::kInjectBatchGapMs);
  }
  return done;
}

// 按解析好的按键序列逐步 SendInput（每步一个 SendInput，步间按 gap_ms 停）。
void InjectKeySequence(const std::wstring& spec, unsigned gap_ms) {
  std::vector<weasel::bamboo::ActionKeyStep> steps;
  if (!weasel::bamboo::ParseActionKeySequence(spec, &steps))
    return;
  const std::vector<std::vector<weasel::bamboo::InjectKeyEvent>> plan =
      weasel::bamboo::PlanKeySequenceEvents(steps);
  for (size_t s = 0; s < plan.size(); ++s) {
    std::vector<INPUT> events;
    events.reserve(plan[s].size());
    for (size_t e = 0; e < plan[s].size(); ++e)
      AppendInjectKeyEvent(&events, plan[s][e].vk, plan[s][e].up);
    if (events.empty())
      break;
    ::SendInput(static_cast<UINT>(events.size()), events.data(), sizeof(INPUT));
    if (s + 1 < plan.size() && gap_ms > 0)
      ::Sleep(gap_ms);
  }
}

// n16h：AI 回复用 KEYEVENTF_UNICODE 注入（与 BambooVoice\TextInjector.cs 一致）。
// 每批 ≤ kInjectUnicodeBatch 个 UTF-16 码元、不拆代理对；每个码元发 down + up。
// 返回完整发出的 UTF-16 码元数（用于写回退账本和诊断日志）。
size_t InjectUnicodeText(const std::wstring& text) {
  const std::vector<std::wstring> batches = weasel::bamboo::PlanUnicodeBatches(
      text, weasel::bamboo::kInjectUnicodeBatch);
  size_t done = 0;
  for (size_t b = 0; b < batches.size(); ++b) {
    const std::wstring& s = batches[b];
    std::vector<INPUT> events;
    events.reserve(s.size() * 2);
    for (size_t i = 0; i < s.size(); ++i) {
      for (int up = 0; up < 2; ++up) {
        INPUT in = {};
        in.type = INPUT_KEYBOARD;
        in.ki.wVk = 0;
        in.ki.wScan = static_cast<WORD>(s[i]);
        in.ki.dwFlags =
            KEYEVENTF_UNICODE | (up ? KEYEVENTF_KEYUP : 0);
        events.push_back(in);
      }
    }
    const UINT want = static_cast<UINT>(events.size());
    const UINT sent = ::SendInput(want, events.data(), sizeof(INPUT));
    if (sent != want) {
      done += weasel::bamboo::InjectedUnicodeUnits(s.size(), sent);
      if (sent & 1) {
        // 只成功了一个 down：补一个 up，别把键挂在按下状态；该码元不计入 done。
        INPUT up = {};
        up.type = INPUT_KEYBOARD;
        up.ki.wVk = 0;
        up.ki.wScan = static_cast<WORD>(s[sent / 2]);
        up.ki.dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP;
        ::SendInput(1, &up, sizeof(INPUT));
      }
      break;
    }
    done += s.size();
    if (b + 1 < batches.size())
      ::Sleep(weasel::bamboo::kInjectBatchGapMs);
  }
  return done;
}

// BambooIME（n16j）：剪贴板改由服务端后台线程（注入线程）读取，对照 rime-actions
// 的 clipboard_request / clipboard_take：不在按键回调里读，也不让 TSF 在宿主进程
// 的编辑会话里读（n16i 真机 TSF 侧读剪贴板整条路都没跑通）。
// 返回三种结果：kBusy=OpenClipboard 失败（别的程序占着，可重试）；kEmpty=打开了但
// 没有 CF_UNICODETEXT；kText=取到文本。
enum class ClipboardRead { kBusy, kEmpty, kText };

ClipboardRead ReadClipboardUnicode(std::wstring* out) {
  if (out)
    out->clear();
  if (!::OpenClipboard(NULL))
    return ClipboardRead::kBusy;
  ClipboardRead result = ClipboardRead::kEmpty;
  HANDLE data = ::GetClipboardData(CF_UNICODETEXT);
  if (data) {
    const wchar_t* p = static_cast<const wchar_t*>(::GlobalLock(data));
    if (p) {
      if (out)
        out->assign(p);
      ::GlobalUnlock(data);
      result = ClipboardRead::kText;
    }
  }
  ::CloseClipboard();
  return result;
}

// rime-actions 读剪贴板超时 5 秒（CLIP_TIMEOUT_S）。
const ULONGLONG kAiClipboardReadTimeoutMs = 5000;

}  // namespace

bool RimeWithWeaselHandler::_BambooEnsureInjectThreadLocked() {
  namespace bb = weasel::bamboo;
  if (m_bamboo_inject_started)
    return true;
  try {
    m_bamboo_inject_thread =
        std::thread(&RimeWithWeaselHandler::_BambooInjectWorker, this);
  } catch (...) {
    bb::DiagLog(L"inject: worker thread start failed");
    return false;
  }
  m_bamboo_inject_started = true;
  m_bamboo_inject_stop = false;
  return true;
}

void RimeWithWeaselHandler::_ScheduleBambooBackspace(int code_points) {
  namespace bb = weasel::bamboo;
  if (code_points <= 0)
    return;
  {
    std::lock_guard<std::mutex> lock(m_bamboo_inject_mutex);
    if (m_bamboo_revert_busy) {
      // rime-actions：上一次回退还没完成时，新请求直接丢弃（不重复扣账本）。
      bb::DiagLog(L"revert: busy, ignore asked=" +
                  std::to_wstring(code_points));
      return;
    }
    m_bamboo_revert_busy = true;
  }
  BambooInjectJob job;
  job.keys = false;
  job.count = code_points;
  job.foreground = ::GetForegroundWindow();
  {
    std::lock_guard<std::mutex> lock(m_bamboo_ledger_mutex);
    job.ledger_before = m_bamboo_ledger.Size();
  }
  {
    std::lock_guard<std::mutex> lock(m_bamboo_inject_mutex);
    if (!_BambooEnsureInjectThreadLocked()) {
      m_bamboo_revert_busy = false;
      bb::DiagLog(L"revert: worker thread start failed");
      return;
    }
    m_bamboo_inject_queue.push_back(job);
  }
  m_bamboo_inject_cv.notify_one();
}

void RimeWithWeaselHandler::_ScheduleBambooKeys(const std::wstring& spec,
                                                unsigned gap_ms) {
  namespace bb = weasel::bamboo;
  std::vector<bb::ActionKeyStep> steps;
  if (!bb::ParseActionKeySequence(spec, &steps) || steps.empty())
    return;
  BambooInjectJob job;
  job.keys = true;
  job.spec = spec;
  job.gap_ms = gap_ms > static_cast<unsigned>(bb::kActionsMaxKeyGapMs)
                   ? static_cast<unsigned>(bb::kActionsMaxKeyGapMs)
                   : gap_ms;
  job.foreground = ::GetForegroundWindow();
  {
    std::lock_guard<std::mutex> lock(m_bamboo_inject_mutex);
    if (!_BambooEnsureInjectThreadLocked()) {
      bb::DiagLog(L"keys: worker thread start failed");
      return;
    }
    m_bamboo_inject_queue.push_back(job);
  }
  m_bamboo_inject_cv.notify_one();
}

void RimeWithWeaselHandler::_BambooInjectWorker() {
  namespace bb = weasel::bamboo;
  for (;;) {
    BambooInjectJob job;
    std::shared_ptr<BambooAiJob> ai_job;
    bool clip = false;
    {
      std::unique_lock<std::mutex> lock(m_bamboo_inject_mutex);
      // n16h：队列空但还有 AI 请求在等结果时，最多 50ms 看一次 done。HTTP 线程
      // 只持有 job 的 shared_ptr、不持有 handler，不能替我们 notify 这里的条件变量，
      // 所以用带超时的等待（回复晚到几十毫秒无所谓）。
      for (;;) {
        if (m_bamboo_inject_stop)
          break;
        if (!m_bamboo_inject_queue.empty())
          break;
        // n16j：剪贴板发送不再等 TSF 回传文字，由本线程自己读（见 ReadClipboardUnicode）。
        if (m_bamboo_ai_phase == bb::kAiPhaseNeedClipboard) {
          clip = true;
          break;
        }
        if (!m_bamboo_ai_job) {
          m_bamboo_inject_cv.wait(lock);
          continue;
        }
        bool ai_done = false;
        {
          std::lock_guard<std::mutex> job_lock(m_bamboo_ai_job->mutex);
          ai_done = m_bamboo_ai_job->done;
        }
        if (ai_done) {
          ai_job = m_bamboo_ai_job;
          break;
        }
        m_bamboo_inject_cv.wait_for(lock, std::chrono::milliseconds(50));
      }
      if (m_bamboo_inject_stop)
        break;
      if (clip) {
        // 剪贴板读取的收尾在锁外做（_BambooAiClipboardDeliver 可能调 _BambooAiBegin
        // 重新拿 m_bamboo_inject_mutex）。
      } else if (ai_job) {
        // 先把 m_bamboo_ai_job 取到局部（_BambooAiDeliver 收尾时复位成员）。
      } else {
        job = m_bamboo_inject_queue.front();
        m_bamboo_inject_queue.pop_front();
      }
    }

    if (clip) {
      _BambooAiClipboardDeliver();
      continue;
    }

    if (ai_job) {
      _BambooAiDeliver(ai_job);
      continue;
    }

    // 等触发键这一轮先处理完：_Respond 要把「已清 composition」回给 TSF，
    // 之后注入的退格才会落到应用，而不是被仍在 composing 的界面吃掉。
    ::Sleep(bb::kInjectFireDelayMs);

    if (job.keys) {
      bb::DiagLog(L"keys: inject gap_ms=" + std::to_wstring(job.gap_ms));
      InjectKeySequence(job.spec, job.gap_ms);
      continue;
    }

    const HWND fg = ::GetForegroundWindow();
    if (job.foreground && fg != job.foreground) {
      // 触发之后前台窗口变了：不猜往哪儿删、也不动账本（rime-actions 同样放弃）。
      bb::DiagLog(L"revert: abort, foreground changed asked=" +
                  std::to_wstring(job.count));
      std::lock_guard<std::mutex> lock(m_bamboo_inject_mutex);
      m_bamboo_revert_busy = false;
      continue;
    }

    const int delivered = InjectBackspaces(job.count);
    const int done = bb::InjectedBackspaces(job.count, delivered);
    int ledger_before = 0;
    int ledger_after = 0;
    {
      std::lock_guard<std::mutex> lock(m_bamboo_ledger_mutex);
      ledger_before = m_bamboo_ledger.Size();
      if (done > 0)
        m_bamboo_ledger.Consume(done);
      ledger_after = m_bamboo_ledger.Size();
    }
    bb::DiagLog(L"revert: injected done=" + std::to_wstring(done) +
                L" asked=" + std::to_wstring(job.count) +
                L" ledger_before=" + std::to_wstring(ledger_before) +
                L" ledger_after=" + std::to_wstring(ledger_after));
    if (done == 0)
      _BambooNotice(bb::kNoticeRevertFailed);
    {
      std::lock_guard<std::mutex> lock(m_bamboo_inject_mutex);
      m_bamboo_revert_busy = false;
    }
  }
}

// BambooIME（n16h）：AI 回复的服务端注入（在注入线程里执行）。
// 旧做法是 TSF 150ms 定时器轮询结果、再 RequestEditSession 写入；真机上 TSF 的
// SetTimer 回调不触发（与 n16f 的退格/按键同一现象），结果永远不写入、状态机也
// 永远停在 Waiting。现在改由这里直接 SendInput(KEYEVENTF_UNICODE) 写入光标处，
// 成功写入的文本记入回退账本；写完（无论成败）把阶段复位为 Idle。
void RimeWithWeaselHandler::_BambooAiDeliver(
    const std::shared_ptr<BambooAiJob>& job) {
  namespace bb = weasel::bamboo;
  bool ok = false;
  bool send_after = false;
  HWND foreground = NULL;
  std::wstring content;
  std::wstring error;
  {
    std::lock_guard<std::mutex> lock(job->mutex);
    ok = job->ok;
    send_after = job->send_after;
    foreground = job->foreground;
    content = job->result;
    error = job->error;
  }
  // 收尾：先在持锁下复位成员，再在锁外弹提示（提示回调是异步 PostMessage）。
  auto finish = [this, job]() {
    std::lock_guard<std::mutex> lock(m_bamboo_inject_mutex);
    if (m_bamboo_ai_job == job)
      m_bamboo_ai_job.reset();
    m_bamboo_ai_phase = bb::kAiPhaseIdle;
  };

  if (!ok) {
    if (error.empty())
      error = L"未知错误";
    bb::DiagLog(L"ai: failed error=" + error);
    finish();
    _BambooNoticeText(L"AI 失败：" + error);
    return;
  }
  const std::wstring text = bb::PrepareAiInjectText(content, send_after);
  if (bb::AiTrim(text).empty()) {
    finish();
    _BambooNotice(bb::kNoticeAiInsertFailed);
    return;
  }
  if (foreground && ::GetForegroundWindow() != foreground) {
    bb::DiagLog(L"ai: abort, foreground changed units=" +
                std::to_wstring(text.size()));
    finish();
    _BambooNotice(bb::kNoticeAiLostFocus);
    return;
  }
  const size_t sent = InjectUnicodeText(text);
  if (sent > 0) {
    std::lock_guard<std::mutex> ledger_lock(m_bamboo_ledger_mutex);
    // n16j：AI 回复标成「AI 来源」（rime-actions 的 entry.ai）：下一次发送拼句时
    // 遇到它就停，不会把上一轮回答当成用户输入；回退仍可照常删掉它。
    m_bamboo_ledger.Record(text.substr(0, sent), true);
  }
  bb::DiagLog(L"ai: injected units=" + std::to_wstring(sent) +
              L" want=" + std::to_wstring(text.size()));
  finish();
  if (sent == 0)
    _BambooNotice(bb::kNoticeAiInsertFailed);
}

void RimeWithWeaselHandler::_BambooInjectStop() {
  {
    std::lock_guard<std::mutex> lock(m_bamboo_inject_mutex);
    if (!m_bamboo_inject_started)
      return;
    m_bamboo_inject_stop = true;
    m_bamboo_inject_queue.clear();
    m_bamboo_revert_busy = false;
  }
  m_bamboo_inject_cv.notify_all();
  if (m_bamboo_inject_thread.joinable())
    m_bamboo_inject_thread.join();
  std::lock_guard<std::mutex> lock(m_bamboo_inject_mutex);
  m_bamboo_inject_started = false;
  m_bamboo_inject_stop = false;
  m_bamboo_ai_job.reset();
  m_bamboo_ai_phase = weasel::bamboo::kAiPhaseIdle;
}

// ---------------------------------------------------------------------------
// BambooIME（n16b）: AI 助手的 server 侧逻辑
// ---------------------------------------------------------------------------

namespace bb = weasel::bamboo;

void RimeWithWeaselHandler::_BambooNoticeText(const std::wstring& text) {
  if (text.empty())
    return;
  LOG(INFO) << "bamboo notice text: units=" << text.size();
  if (_BambooNoticeCallback)
    _BambooNoticeCallback(text);
}

// BambooIME（n38）: 外语学习快捷码。wy; 切换并持久化设置里的「启用外语学习」
// （与设置页复选框同一状态，写入 bamboo-ext.conf 的 glossary.enabled）；tc;（AI
// 退出码）在 AI 模式或外语学习已开启时把两者一并退出。
bool RimeWithWeaselHandler::_TryBambooGlossaryKey(
    RimeSessionId session_id, const weasel::KeyEvent& keyEvent) {
  const unsigned mask = keyEvent.mask;
  if (mask & (bb::kAiMaskRelease | bb::kAiMaskControl | bb::kAiMaskAlt |
              bb::kAiMaskSuper | bb::kAiMaskMeta | bb::kAiMaskLock))
    return false;
  if (keyEvent.keycode < 0x21 || keyEvent.keycode > 0x7e)
    return false;
  const wchar_t typed = static_cast<wchar_t>(keyEvent.keycode);
  if (typed != L';')
    return false;

  std::wstring raw;
  if (RIME_API_AVAILABLE(rime_api, get_input)) {
    const char* raw_utf8 = rime_api->get_input(session_id);
    if (raw_utf8 && raw_utf8[0])
      raw = u8tow(raw_utf8);
  }
  if (raw.empty())
    return false;

  if (bb::MatchesGlossaryToggleCode(raw, typed)) {
    const bb::ExtConfig& before = m_bamboo_config.Get();
    const bool enabled = !before.glossary.enabled;
    const bool other_on = before.wenquxing.enabled;
    rime_api->clear_composition(session_id);
    bool ok = bb::WriteGlossaryEnabled(enabled);
    if (ok && enabled && other_on)
      ok = bb::WriteWenquxingEnabled(false);
    if (ok) {
      m_bamboo_config.Invalidate();
      if (enabled && other_on)
        _BambooNoticeText(L"外语学习已开启（wy;），文曲星已关闭");
      else
        _BambooNotice(enabled ? bb::kNoticeGlossaryOn : bb::kNoticeGlossaryOff);
    } else {
      _BambooNotice(bb::kNoticeGlossarySaveFailed);
    }
    return true;
  }

  if (bb::MatchesWenquxingToggleCode(raw, typed)) {
    const bb::ExtConfig& before = m_bamboo_config.Get();
    const bool enabled = !before.wenquxing.enabled;
    const bool other_on = before.glossary.enabled;
    rime_api->clear_composition(session_id);
    bool ok = bb::WriteWenquxingEnabled(enabled);
    if (ok && enabled && other_on)
      ok = bb::WriteGlossaryEnabled(false);
    if (ok) {
      m_bamboo_config.Invalidate();
      if (enabled && other_on)
        _BambooNoticeText(L"文曲星已开启（mj;），外语学习已关闭");
      else
        _BambooNotice(enabled ? bb::kNoticeWenquxingOn : bb::kNoticeWenquxingOff);
    } else {
      _BambooNotice(bb::kNoticeWenquxingSaveFailed);
    }
    return true;
  }

  const bb::ExtConfig& cfg = m_bamboo_config.Get();
  const bool armed = !m_bamboo_ai_armed.empty();
  const bool glossary_on = cfg.glossary.enabled;
  const bool wenquxing_on = cfg.wenquxing.enabled;
  if (!bb::MatchesAiCode(cfg.ai.exit_code, raw, typed))
    return false;
  // 没有可退出的模式时不在这里接管：AI 助手启用时沿用原来的「当前没有开启
  // AI 模式」提示，未启用时 tc; 不拦键。
  if (!armed && !glossary_on && !wenquxing_on)
    return false;

  rime_api->clear_composition(session_id);
  if (armed) {
    m_bamboo_ai_armed.clear();
    m_bamboo_ai_last_tap = 0;
  }
  bool glossary_off = true;
  if (glossary_on) {
    glossary_off = bb::WriteGlossaryEnabled(false);
    if (glossary_off)
      m_bamboo_config.Invalidate();
  }
  bool wenquxing_off = true;
  if (wenquxing_on) {
    wenquxing_off = bb::WriteWenquxingEnabled(false);
    if (wenquxing_off)
      m_bamboo_config.Invalidate();
  }
  if (!glossary_off)
    _BambooNotice(bb::kNoticeGlossarySaveFailed);
  else if (!wenquxing_off)
    _BambooNotice(bb::kNoticeWenquxingSaveFailed);
  else if (armed && glossary_on && wenquxing_on)
    _BambooNotice(bb::kNoticeAllModesOffWenquxing);
  else if (armed && glossary_on)
    _BambooNotice(bb::kNoticeAllModesOff);
  else if (armed && wenquxing_on)
    _BambooNoticeText(L"已退出 AI 模式与文曲星");
  else if (glossary_on && wenquxing_on)
    _BambooNoticeText(L"已退出外语学习与文曲星");
  else if (armed)
    _BambooNotice(bb::kNoticeAiModeOff);
  else if (glossary_on)
    _BambooNotice(bb::kNoticeGlossaryOff);
  else
    _BambooNotice(bb::kNoticeWenquxingOff);
  return true;
}

bool RimeWithWeaselHandler::_TryBambooAiKey(RimeSessionId session_id,
                                            const weasel::KeyEvent& keyEvent) {
  const bb::AiConfig& ai = m_bamboo_config.Get().ai;
  if (!ai.enabled)
    return false;
  const unsigned mask = keyEvent.mask;
  if (mask & bb::kAiMaskRelease)
    return false;

  // 组合键（Ctrl+; / Ctrl+Alt+;）。
  if (ai.combo_enabled &&
      bb::ComboMatches(bb::ParseKeyCombo(ai.combo), keyEvent.keycode, mask)) {
    return _BambooAiDispatch(session_id, false);
  }
  if (ai.clip_combo_enabled &&
      bb::ComboMatches(bb::ParseKeyCombo(ai.clip_combo), keyEvent.keycode, mask)) {
    return _BambooAiDispatch(session_id, true);
  }

  // 后面的触发码/双击只认干净的、无修饰键的可见 ASCII 字符键。
  if (mask & (bb::kAiMaskControl | bb::kAiMaskAlt | bb::kAiMaskSuper |
              bb::kAiMaskMeta | bb::kAiMaskLock))
    return false;
  if (keyEvent.keycode < 0x21 || keyEvent.keycode > 0x7e)
    return false;
  const wchar_t typed = static_cast<wchar_t>(keyEvent.keycode);

  std::wstring raw;
  if (RIME_API_AVAILABLE(rime_api, get_input)) {
    const char* raw_utf8 = rime_api->get_input(session_id);
    if (raw_utf8 && raw_utf8[0])
      raw = u8tow(raw_utf8);
  }

  const bool armed = !m_bamboo_ai_armed.empty();
  // n16i：双击发送键不再要求先进入某个 AI 模式。fallback_default 开启时按「默认」
  // 模式发送（与组合键一致）；之前 armed && 让「开了双击发送键但没进模式」的用户
  // 只看到第一个 / 被交给 Rime、// 直接上屏（用户反馈 m01486）。
  const bool is_send_tap = ai.double_tap_enabled &&
                           !ai.send_key.empty() && typed == ai.send_key[0];

  if (!raw.empty()) {
    // 1) 退出码
    if (bb::MatchesAiCode(ai.exit_code, raw, typed)) {
      rime_api->clear_composition(session_id);
      if (armed) {
        m_bamboo_ai_armed.clear();
        _BambooNotice(bb::kNoticeAiModeOff);
      } else {
        _BambooNoticeText(L"当前没有开启 AI 模式");
      }
      return true;
    }
    // 2) 剪贴板码
    if (ai.clip_enabled && bb::MatchesAiCode(ai.clip_code, raw, typed)) {
      rime_api->clear_composition(session_id);
      if (!_BambooAiDispatch(session_id, true))
        _BambooNoticeText(L"未进入 AI 模式，已忽略");
      return true;
    }
    // 3) 模式触发码
    for (size_t i = 0; i < ai.modes.size(); ++i) {
      const bb::AiMode& m = ai.modes[i];
      if (m.code.empty() || !bb::MatchesAiCode(m.code, raw, typed))
        continue;
      rime_api->clear_composition(session_id);
      m_bamboo_ai_last_tap = 0;
      if (m_bamboo_ai_armed == m.id) {
        m_bamboo_ai_armed.clear();
        _BambooNotice(bb::kNoticeAiModeOff);
      } else {
        m_bamboo_ai_armed = m.id;
        _BambooNoticeText(L"AI：" + m.name + L"（" + m.code + L"）");
      }
      return true;
    }
    // 4) 发送键（双击）
    if (is_send_tap) {
      const ULONGLONG now = ::GetTickCount64();
      const bool doubled =
          m_bamboo_ai_last_tap != 0 &&
          now - m_bamboo_ai_last_tap <= (ULONGLONG)ai.double_tap_ms;
      if (doubled) {
        m_bamboo_ai_last_tap = 0;
        if (!_BambooAiDispatch(session_id, false)) {
          _BambooNotice(bb::kNoticeAiModeOff);
          _BambooNoticeText(L"当前没有开启 AI 模式");
        }
        return true;
      }
      m_bamboo_ai_last_tap = now;
      return false;  // 和 Android 一致：raw 非空时这一下交给 Rime
    }
    m_bamboo_ai_last_tap = 0;
    return false;
  }

  // raw 为空：双击发送键时吞掉第一下、第二下发送。
  if (is_send_tap) {
    const ULONGLONG now = ::GetTickCount64();
    const bool doubled =
        m_bamboo_ai_last_tap != 0 &&
        now - m_bamboo_ai_last_tap <= (ULONGLONG)ai.double_tap_ms;
    if (doubled) {
      m_bamboo_ai_last_tap = 0;
      if (!_BambooAiDispatch(session_id, false)) {
        _BambooNotice(bb::kNoticeAiModeOff);
        _BambooNoticeText(L"当前没有开启 AI 模式");
      }
      return true;
    }
    m_bamboo_ai_last_tap = now;
    return true;
  }
  m_bamboo_ai_last_tap = 0;
  return false;
}

bool RimeWithWeaselHandler::_BambooAiDispatch(RimeSessionId session_id,
                                              bool from_clipboard) {
  const bb::AiConfig& ai = m_bamboo_config.Get().ai;
  const bb::AiMode* m = ai.ResolveMode(m_bamboo_ai_armed);
  if (!m) {
    bb::DiagLog(L"ai: dispatch ignored no-mode armed_units=" +
                std::to_wstring(m_bamboo_ai_armed.size()) +
                L" fallback_default=" +
                std::to_wstring(ai.fallback_default ? 1 : 0));
    return false;
  }
  const bb::AiMode mode = *m;
  if (m_bamboo_ai_phase != bb::kAiPhaseIdle) {
    _BambooNotice(bb::kNoticeAiBusy);
    return true;
  }
  bb::DiagLog(L"ai: dispatch source=" +
              (from_clipboard ? std::wstring(L"clipboard")
                              : std::wstring(L"text")) +
              L" mode=" + mode.id + L" armed=" +
              (m_bamboo_ai_armed.empty() ? std::wstring(L"no")
                                         : std::wstring(L"yes")));
  _BambooAiSend(session_id, mode, from_clipboard);
  return true;
}

// BambooIME（n16j）：读剪贴板并交给 _BambooAiBegin。只在注入线程里调用
// （_BambooAiSend 设 kAiPhaseNeedClipboard 后 notify，_BambooInjectWorker 转到这里）。
void RimeWithWeaselHandler::_BambooAiClipboardDeliver() {
  namespace bb = weasel::bamboo;
  const bb::AiConfig ai = m_bamboo_config.Get().ai;
  const bb::AiMode mode = m_bamboo_ai_mode;
  std::wstring text;
  const ULONGLONG started = ::GetTickCount64();
  ClipboardRead read = ClipboardRead::kBusy;
  for (;;) {
    read = ReadClipboardUnicode(&text);
    if (read != ClipboardRead::kBusy)
      break;
    if (::GetTickCount64() - started >= kAiClipboardReadTimeoutMs)
      break;
    ::Sleep(20);
  }
  if (read == ClipboardRead::kBusy) {
    bb::DiagLog(L"ai: clipboard read timed out elapsed_ms=" +
                std::to_wstring(::GetTickCount64() - started));
    m_bamboo_ai_phase = bb::kAiPhaseIdle;
    _BambooNotice(bb::kNoticeAiClipboardBusy);
    return;
  }
  const std::wstring t = bb::AiTrim(text);
  // n16i：剪贴板内容原样整段发送（不分句，也不再经过命名管道 / TSF）。
  bb::DiagLog(L"ai: clipboard source=server raw_units=" +
              std::to_wstring(text.size()) + L" send_units=" +
              std::to_wstring(t.size()));
  if (t.empty()) {
    m_bamboo_ai_phase = bb::kAiPhaseIdle;
    _BambooNotice(bb::kNoticeAiNoClipboard);
    return;
  }
  _BambooAiBegin(0, t, mode);
}

void RimeWithWeaselHandler::_BambooAiSend(RimeSessionId session_id,
                                          const bb::AiMode& mode,
                                          bool from_clipboard) {
  const bb::AiConfig ai = m_bamboo_config.Get().ai;  // 副本
  m_bamboo_ai_mode = mode;
  m_bamboo_ai_from_clipboard = from_clipboard;
  if (from_clipboard) {
    // n16j：不再下发 bamboo.ai=clip 让 TSF 读剪贴板 —— 由 WeaselServer 自己的
    // 注入线程读（rime-actions 的 clipboard_request / clipboard_take 同款）。
    {
      std::lock_guard<std::mutex> lock(m_bamboo_inject_mutex);
      if (!_BambooEnsureInjectThreadLocked()) {
        m_bamboo_ai_phase = bb::kAiPhaseIdle;
        _BambooNoticeText(L"AI 工作线程启动失败");
        return;
      }
      m_bamboo_ai_phase = bb::kAiPhaseNeedClipboard;
    }
    m_bamboo_inject_cv.notify_one();
    return;
  }

  bool composing = false;
  {
    RIME_STRUCT(RimeStatus, status);
    if (rime_api->get_status(session_id, &status)) {
      composing = !!status.is_composing;
      rime_api->free_status(&status);
    }
  }
  std::wstring preview;
  if (composing) {
    RIME_STRUCT(RimeContext, ctx);
    if (rime_api->get_context(session_id, &ctx)) {
      if (ctx.commit_text_preview && ctx.commit_text_preview[0])
        preview = u8tow(ctx.commit_text_preview);
      else if (ctx.composition.preedit && ctx.composition.preedit[0])
        preview = u8tow(ctx.composition.preedit);
      rime_api->free_context(&ctx);
    }
  }
  const std::wstring trimmed_preview = bb::AiTrim(preview);
  if (ai.source != L"committed" && !trimmed_preview.empty()) {
    if (ai.discard_composition)
      rime_api->clear_composition(session_id);
    else
      rime_api->commit_composition(session_id);
    _BambooAiBegin(session_id, trimmed_preview, mode);
    return;
  }
  if (ai.source == L"composition") {
    _BambooNotice(bb::kNoticeAiNoComposition);
    return;
  }
  if (composing)
    rime_api->clear_composition(session_id);
  // n16j：不再让 TSF 去输入框读「光标前/选区」，改为从回退账本往回拼 —— 与
  // rime-actions 的 ai_current_text 一致：从最近一条上屏往回拼到上一句结束标点
  // （遇到 AI 自己的回复条目就停），所以一句话分几次上屏也能拼完整，光标在
  // 哪里、宿主输入框读不读得到文字都不影响。sentence_only 只决定是否再切最后
  // 一句（关闭 = 发送拼出来的整段）。
  std::wstring recent;
  bool have_recent = false;
  {
    std::lock_guard<std::mutex> ledger_lock(m_bamboo_ledger_mutex);
    have_recent = m_bamboo_ledger.RecentUserText(ai.sentence_marks, &recent);
  }
  std::wstring send;
  if (have_recent) {
    send = ai.sentence_only
               ? bb::LastSentenceSegment(recent, ai.sentence_marks)
               : recent;
  }
  send = bb::AiTrim(send);
  bb::DiagLog(L"ai: read source=ledger raw_units=" +
              std::to_wstring(recent.size()) + L" send_units=" +
              std::to_wstring(send.size()));
  if (send.empty()) {
    m_bamboo_ai_phase = bb::kAiPhaseIdle;
    _BambooNotice(bb::kNoticeAiNoText);
    return;
  }
  _BambooAiBegin(session_id, send, mode);
}

void RimeWithWeaselHandler::_BambooAiBegin(RimeSessionId session_id,
                                           const std::wstring& text,
                                           const bb::AiMode& mode) {
  (void)session_id;
  const bb::AiConfig ai = m_bamboo_config.Get().ai;
  const std::wstring send_text = bb::AiTrim(text);
  if (send_text.empty()) {
    m_bamboo_ai_phase = bb::kAiPhaseIdle;
    _BambooNotice(bb::kNoticeAiNoText);
    return;
  }
  const std::wstring url = bb::NormalizeAiUrl(ai.base_url);
  const std::wstring model =
      ai.model.empty() ? std::wstring(bb::kAiDefaultModel) : ai.model;
  const std::string body = bb::BuildChatRequestJson(
      model, mode.prompt, send_text, ai.temperature, ai.max_tokens);
  bool key_ok = false;
  const std::wstring api_key = bb::AiUnprotectSecret(ai.api_key, &key_ok);
  const int timeout_ms = ai.timeout_ms;

  auto job = std::make_shared<BambooAiJob>();
  job->foreground = ::GetForegroundWindow();
  job->send_after = ai.send_after;
  {
    std::lock_guard<std::mutex> lock(m_bamboo_inject_mutex);
    // n16h：结果由注入线程写入，这里确保线程已启动并登记当前 AI 任务。
    if (!_BambooEnsureInjectThreadLocked()) {
      m_bamboo_ai_phase = bb::kAiPhaseIdle;
      _BambooNoticeText(L"AI 工作线程启动失败");
      return;
    }
    m_bamboo_ai_job = job;
    m_bamboo_ai_phase = bb::kAiPhaseWaiting;
  }
  m_bamboo_inject_cv.notify_one();
  bb::DiagLog(L"ai: request url=" + url + L" timeout_ms=" +
              std::to_wstring(timeout_ms) + L" text_units=" +
              std::to_wstring(send_text.size()));
  _BambooNoticeText(L"AI 请求中…");

  try {
    std::thread worker([job, url, api_key, key_ok, body, timeout_ms]() {
    const ULONGLONG started = ::GetTickCount64();
    bb::AiHttpResult r;
    if (!key_ok)
      r.error = L"API Key 无法解密，请在设置中重新填写";
    else
      r = bb::AiPostJson(url, api_key, body, timeout_ms);

    std::wstring content;
    std::wstring error;
    bool ok = false;
    if (!r.error.empty()) {
      error = r.error;
    } else if (r.status >= 200 && r.status < 300) {
      ok = bb::ExtractAiContent(r.body, &content, &error);
      if (ok && content.empty()) {
        ok = false;
        error = L"AI 返回内容为空";
      }
      if (!ok && error.empty())
        error = L"AI 返回内容为空";
    } else {
      std::wstring e;
      bb::ExtractAiContent(r.body, &content, &e);
      wchar_t code[32];
      wsprintfW(code, L"HTTP %d", r.status);
      error = code;
      if (!e.empty())
        error += L"：" + e;
    }

    {
      std::lock_guard<std::mutex> lock(job->mutex);
      job->done = true;
      job->ok = ok;
      job->result = content;
      job->error = ok ? std::wstring() : error;
    }
    bb::DiagLog(L"ai: http done status=" + std::to_wstring(r.status) +
                L" elapsed_ms=" +
                std::to_wstring(::GetTickCount64() - started) +
                L" body_bytes=" + std::to_wstring(r.body.size()) +
                L" ok=" + std::to_wstring(ok ? 1 : 0) +
                L" error_units=" + std::to_wstring(error.size()));
    });
    worker.detach();
  } catch (...) {
    {
      std::lock_guard<std::mutex> lock(m_bamboo_inject_mutex);
      if (m_bamboo_ai_job == job)
        m_bamboo_ai_job.reset();
      m_bamboo_ai_phase = bb::kAiPhaseIdle;
    }
    _BambooNoticeText(L"AI 请求线程启动失败");
  }
}

void RimeWithWeaselHandler::BambooAiText(LPWSTR buffer,
                                         WeaselSessionId ipc_id) {
  // n16j：TSF 不再参与取文字：句子在服务端从回退账本拼（_BambooAiSend），剪贴板
  // 由服务端注入线程读（_BambooAiClipboardDeliver），服务端也不再下发
  // bamboo.ai=clip / bamboo.ai=read。这里保留 IPC 入口只为兼容（旧 TSF 回传也忽略）。
  (void)buffer;
  (void)ipc_id;
}

DWORD RimeWithWeaselHandler::BambooAiPoll(WeaselSessionId ipc_id,
                                          std::wstring* text) {
  (void)ipc_id;
  (void)text;
  // BambooIME（n16h）：AI 回复改由 WeaselServer 注入线程直接写入（TSF 的 SetTimer
  // 轮询在真机上不触发）。保留 RPC 只为兼容旧 TSF：永远返回 Idle，不改状态机。
  return bb::kAiPollIdle;
}

// ---------------------------------------------------------------------------
// BambooIME（n16c）: 快捷动作的 server 侧逻辑
// ---------------------------------------------------------------------------

bool RimeWithWeaselHandler::_TryBambooActionsKey(
    RimeSessionId session_id, const weasel::KeyEvent& keyEvent) {
  // 只响应干净的按键（和回退触发码同一套约束）。
  if (keyEvent.mask & (ibus::Modifier::RELEASE_MASK |
                       ibus::Modifier::CONTROL_MASK |
                       ibus::Modifier::ALT_MASK |
                       ibus::Modifier::SUPER_MASK |
                       ibus::Modifier::META_MASK |
                       ibus::Modifier::LOCK_MASK))
    return false;
  if (keyEvent.keycode < 0x21 || keyEvent.keycode > 0x7e)
    return false;
  const weasel::bamboo::ExtConfig& cfg = m_bamboo_config.Get();
  const weasel::bamboo::ActionsConfig& ac = cfg.actions;
  if (!ac.enabled)
    return false;
  if (ac.entries.empty()) {
    // n16g：配置已启用却没有任何有效条目（重复/无效/与回退冲突）时留一条诊断，
    // 同一个「空配置」状态只记一次，避免每次按键刷屏。
    if (!m_bamboo_actions_empty_warned) {
      m_bamboo_actions_empty_warned = true;
      weasel::bamboo::DiagLog(
          L"actions: enabled but entries=0 defaults=" +
          std::to_wstring(ac.defaults ? 1 : 0) + L" shortcuts_units=" +
          std::to_wstring(ac.shortcuts.size()));
    }
    return false;
  }
  m_bamboo_actions_empty_warned = false;
  if (!RIME_API_AVAILABLE(rime_api, get_input))
    return false;
  const char* raw_utf8 = rime_api->get_input(session_id);
  if (!raw_utf8 || !raw_utf8[0])
    return false;
  const std::wstring raw = u8tow(raw_utf8);
  if (raw.empty())
    return false;
  const int idx = weasel::bamboo::MatchActionTrigger(
      ac.entries, raw, static_cast<wchar_t>(keyEvent.keycode));
  if (idx < 0)
    return false;

  // 命中触发码：清掉 Rime 的原始输入（不做上屏），再执行动作。
  rime_api->clear_composition(session_id);
  const weasel::bamboo::ActionEntry entry = ac.entries[idx];
  LOG(INFO) << "bamboo action trigger matched, kind=" << entry.kind
            << ", raw units=" << raw.size();
  weasel::bamboo::DiagLog(L"actions: trigger matched kind=" +
                          std::to_wstring(entry.kind) + L" raw_units=" +
                          std::to_wstring(raw.size()) + L" entries=" +
                          std::to_wstring(ac.entries.size()));
  _RunBambooAction(cfg, entry);
  return true;
}

void RimeWithWeaselHandler::_RunBambooAction(
    const weasel::bamboo::ExtConfig& cfg,
    const weasel::bamboo::ActionEntry& entry) {
  namespace bb = weasel::bamboo;
  const bb::ActionsConfig& ac = cfg.actions;
  switch (entry.kind) {
    case bb::kActionKeys: {
      if (entry.spec.empty())
        break;
      // n16f：改由服务端后台线程 SendInput（TSF 侧的 bamboo.keys 真机未执行）。
      _ScheduleBambooKeys(entry.spec, static_cast<unsigned>(ac.key_gap_ms));
      break;
    }
    case bb::kActionSymbol:
    case bb::kActionSymbolInclude: {
      std::wstring tail;
      int code_points = 0;
      {
        std::lock_guard<std::mutex> ledger_lock(m_bamboo_ledger_mutex);
        if (!m_bamboo_ledger.PeekHistory(ac.max_code_points, &tail,
                                         &code_points) ||
            tail.empty())
          break;
      }
      const int need = bb::SymbolDeleteCount(
          tail, ac.symbols, entry.kind == bb::kActionSymbolInclude);
      if (need <= 0)
        break;
      // n16f：只删 need 个码点，交服务端后台 SendInput 退格。
      _ScheduleBambooBackspace(need);
      break;
    }
    case bb::kActionDelete: {
      int code_points = 0;
      int ledger_size = 0;
      {
        std::lock_guard<std::mutex> ledger_lock(m_bamboo_ledger_mutex);
        std::wstring expected;
        if (m_bamboo_ledger.PeekTail(cfg.revert_max_code_points, &expected,
                                     &code_points) &&
            expected.empty())
          code_points = 0;
        ledger_size = m_bamboo_ledger.Size();
      }
      if (code_points > 0) {
        bb::DiagLog(L"delete: schedule code_points=" +
                    std::to_wstring(code_points) + L" ledger=" +
                    std::to_wstring(ledger_size));
        _ScheduleBambooBackspace(code_points);
      } else {
        _BambooNotice(bb::kNoticeNothingToRevert);
      }
      break;
    }
    case bb::kActionSearch: {
      std::wstring text;
      bool have_text = false;
      {
        std::lock_guard<std::mutex> ledger_lock(m_bamboo_ledger_mutex);
        have_text = m_bamboo_ledger.LastText(&text);
      }
      if (have_text && !text.empty()) {
        const std::wstring url = bb::BuildSearchUrl(ac.search_url, text);
        if (!url.empty()) {
          LOG(INFO) << "bamboo action search, url units=" << url.size();
          ::ShellExecuteW(NULL, L"open", url.c_str(), NULL, NULL,
                          SW_SHOWNORMAL);
        }
      }
      break;
    }
    case bb::kActionAi: {
      const bb::AiConfig& ai = cfg.ai;
      if (!ai.enabled) {
        _BambooNoticeText(L"AI 助手未启用，请在设置中心开启");
        break;
      }
      const bb::AiMode* mode = NULL;
      if (entry.ai_target.empty()) {
        mode = ai.DefaultMode();
      } else {
        const std::wstring target = bb::ActionLower(entry.ai_target);
        mode = ai.FindMode(target);
        if (!mode) {
          for (size_t i = 0; i < ai.modes.size(); ++i)
            if (bb::ActionLower(ai.modes[i].name) == target) {
              mode = &ai.modes[i];
              break;
            }
        }
      }
      if (!mode) {
        _BambooNoticeText(L"没有名为「" + entry.ai_target + L"」的 AI 模式");
        break;
      }
      if (m_bamboo_ai_armed == mode->id) {
        m_bamboo_ai_armed.clear();
        _BambooNotice(bb::kNoticeAiModeOff);
      } else {
        m_bamboo_ai_armed = mode->id;
        _BambooNoticeText(L"AI：" + mode->name + L"（" + mode->code + L"）");
      }
      break;
    }
    default:
      break;
  }
}
