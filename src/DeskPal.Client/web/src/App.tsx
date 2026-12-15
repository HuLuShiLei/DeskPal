import { useEffect, useRef, useState } from "preact/hooks";
import type { Bridge, CloseAction, PanelState } from "./bridge";
import { HostContext, useHost, useHostServices } from "./host";
import { RoomPage } from "./pages/RoomPage";
import { RulesPage } from "./pages/RulesPage";
import { SettingsPage } from "./pages/SettingsPage";
import { SignupInvitesPage } from "./pages/SignupInvitesPage";
import { StatsPage, type StatsTarget } from "./pages/StatsPage";
import { StatusPage } from "./pages/StatusPage";
import { setLocale, t, type MessageKey } from "./i18n";
import { askSharing } from "./sharing";
import { applyTheme } from "./theme";
import { Flyout, Icon, RoomBadge, TitleBar, type IconName } from "./ui";

/** title：悬停提示和读屏名称，导航放不下全称时用；不写则和 name 相同。 */
const allTabs: { id: Tab; name: MessageKey; icon: IconName; title?: MessageKey }[] = [
  { id: "status", name: "tab.status", icon: "home" },
  { id: "stats", name: "tab.stats", icon: "chart" },
  { id: "room", name: "tab.room", icon: "group" },
  { id: "rules", name: "tab.rules", icon: "filter" },
  { id: "signupInvites", name: "tab.signupInvites", icon: "invite", title: "signup.title" },
  { id: "settings", name: "tab.settings", icon: "settings" },
];

type Tab = "status" | "stats" | "room" | "rules" | "signupInvites" | "settings";

export function App({ bridge }: { bridge: Bridge }) {
  const [state, setState] = useState<PanelState | null>(null);
  const [tab, setTab] = useState<Tab>("status");
  const [statsTarget, setStatsTarget] = useState<StatsTarget>(null);
  const [closeAction, setCloseAction] = useState<CloseAction>("ask");
  const { host, overlay, dialogOpen } = useHostServices(bridge);
  const askedMerge = useRef(false);
  const askedSharing = useRef(false);
  const shownWhatsNew = useRef(false);
  // 启动后的几个对话框一次只弹一个：并入询问 →「帮助改进默认分类」→ 更新内容。前一个关闭后 queueTick 加一，再看下一个。
  const queueBusy = useRef(false);
  const [queueTick, setQueueTick] = useState(0);
  const closing = useRef(false);
  const content = useRef<HTMLElement>(null);

  // 「邀请码」页只给管理员、且服务器要求注册邀请码时显示。
  const tabs = allTabs.filter((x) => x.id !== "signupInvites" || state?.signupInvites);

  // 正在看「邀请码」页时这一项不再显示（重新登录后），回到首页。
  useEffect(() => {
    if (tab === "signupInvites" && state && !state.signupInvites) setTab("status");
  }, [tab, state?.signupInvites]);

  // 各页共用一个滚动容器，换页时回到顶部，否则新页面停在上一页滚到的位置。
  useEffect(() => {
    content.current?.scrollTo({ top: 0 });
  }, [tab]);

  const performClose = (action: Exclude<CloseAction, "ask">) => {
    if (action === "minimize") bridge.notify({ type: "window.minimize" });
    else if (action === "quit") bridge.notify({ type: "window.quit" });
    else bridge.notify({ type: "window.close" });
  };

  const closePanel = async () => {
    if (closing.current) return;
    closing.current = true;
    try {
      if (closeAction === "minimize" || closeAction === "tray" || closeAction === "quit") {
        performClose(closeAction);
        return;
      }
      const answer = await host.ask({
        title: t("app.closeTitle"),
        message: t("app.closeMessage"),
        select: {
          presentation: "radio",
          initial: "tray",
          options: [
            { value: "minimize", name: t("common.minimize") },
            { value: "tray", name: t("settings.closeTray") },
            { value: "quit", name: t("settings.closeQuit") },
          ],
        },
        checkbox: { label: t("app.dontAskAgain"), initial: false },
        okText: t("common.ok"),
      });
      if (!answer.ok) return;
      const action = answer.selected === "minimize" || answer.selected === "quit" ? answer.selected : "tray";
      if (answer.checked) {
        setCloseAction(action);
        await host.run({ type: "settings.closeAction", action });
      }
      performClose(action);
    } finally {
      closing.current = false;
    }
  };

  useEffect(() => {
    bridge.on(async (m) => {
      if (m.type === "state") {
        setLocale(m.state.locale);
        setState(m.state);
      }
      if (m.type === "dialog") {
        const answer = await host.ask({
          title: m.kind === "confirm" ? t("app.confirmTitle") : t("app.noticeTitle"),
          message: m.message,
          cancelText: m.kind === "confirm" ? t("common.cancel") : null,
        });
        bridge.notify({ type: "dialog.answer", dialogId: m.id, ok: answer.ok });
      }
    });
    bridge.notify({ type: "ready" });
  }, []);

  useEffect(() => {
    if (state) applyTheme(state.settings.theme);
  }, [state?.settings.theme]);

  useEffect(() => {
    if (state?.settings.closeAction) setCloseAction(state.settings.closeAction);
  }, [state?.settings.closeAction]);

  useEffect(() => {
    if (!state || queueBusy.current) return;
    // 并入询问排在最前：宿主还在统计本机记录时先不弹别的。
    if (state.localMergeCounting && !askedMerge.current) return;
    let next: (() => Promise<unknown>) | null = null;
    if (state.localMerge && !askedMerge.current) {
      askedMerge.current = true;
      const message = state.localMerge;
      next = async () => {
        // Esc 等于「不并入」。并入不删除任何东西，不用 danger。
        const a = await host.ask({ title: t("merge.title"), message, okText: t("merge.ok"), cancelText: t("merge.cancel") });
        await (a.ok ? host.run({ type: "localData.merge" }, t("merge.done")) : host.run({ type: "localData.skipMerge" }));
      };
    } else if (!state.local && state.settings.shareUsage === null && !askedSharing.current) {
      // 未登录时不问：设置里也没有这一项，登录后照常询问。
      askedSharing.current = true;
      next = () => askSharing(host);
    } else if (state.whatsNew && !shownWhatsNew.current) {
      shownWhatsNew.current = true;
      const news = state.whatsNew;
      next = () =>
        host
          .ask({
            title: news.title,
            message: news.summary,
            sections: news.sections.map((s) => ({ title: s.version, items: s.items })),
            okText: t("common.gotIt"),
            cancelText: null,
          })
          .then(() => host.run({ type: "changelog.seen" }));
    }
    if (!next) return;
    queueBusy.current = true;
    void next().finally(() => {
      queueBusy.current = false;
      setQueueTick((n) => n + 1);
    });
  }, [state, queueTick]);

  return (
    <HostContext.Provider value={host}>
      <div class="window">
        <div class="chrome" inert={dialogOpen}>
          <TitleBar bridge={bridge} onClose={() => void closePanel()}>
            {/* 未登录时没有房间可切换，中间留空。 */}
            {state && !state.local && <RoomSwitcher state={state} onManage={() => setTab("room")} />}
          </TitleBar>
        </div>
        <div class="body" inert={dialogOpen}>
          <nav class="rail" aria-label={t("app.pages")}>
            {tabs.map((item) => (
              <button
                key={item.id}
                class="rail-item"
                aria-current={tab === item.id ? "page" : undefined}
                title={t(item.title ?? item.name)}
                aria-label={item.title && t(item.title)}
                onClick={() => {
                  if (item.id === "stats") setStatsTarget(null);
                  setTab(item.id);
                }}
              >
                <Icon name={item.icon} />
                <span>{t(item.name)}</span>
              </button>
            ))}
            {/* 未登录不连接服务器，不存在连接状态。 */}
            {state && !state.local && (
              <span class={state.connection.connected ? "rail-conn ok" : "rail-conn"} title={state.connection.text} role="status" aria-label={state.connection.text} />
            )}
          </nav>
          <main class="content" ref={content}>
            {!state ? (
              <p class="loading">{t("common.loading")}</p>
            ) : (
              <>
                {!state.connection.connected && !state.local && (
                  <p class="infobar warning" role="status">
                    <Icon name="warning" />
                    {state.connection.text}
                  </p>
                )}
                <div class="page" key={tab}>
                  {tab === "status" && (
                    <StatusPage
                      state={state}
                      onViewStats={(m) => {
                        setStatsTarget(m);
                        setTab("stats");
                      }}
                    />
                  )}
                  {tab === "stats" && <StatsPage state={state} target={statsTarget} onTarget={setStatsTarget} />}
                  {tab === "room" && <RoomPage state={state} />}
                  {tab === "rules" && <RulesPage state={state} />}
                  {tab === "signupInvites" && state.signupInvites && <SignupInvitesPage />}
                  {tab === "settings" && <SettingsPage state={state} />}
                </div>
              </>
            )}
          </main>
        </div>
      </div>
      {overlay}
    </HostContext.Provider>
  );
}

function RoomSwitcher({ state, onManage }: { state: PanelState; onManage: () => void }) {
  const { run } = useHost();
  const current = state.rooms.find((r) => r.id === state.selectedRoomId);
  return (
    <Flyout
      label={t("app.switchRoom")}
      header={t("app.switchRoom")}
      button={
        <>
          <RoomBadge id={current?.id} name={current?.name} size="small" />
          <span class="flyout-label">{current?.name ?? t("app.noRoom")}</span>
          {current?.onlineCount != null && (
            <span class="flyout-meta">
              <span class="online-dot" />
              {t("app.onlineCount", { count: current.onlineCount })}
            </span>
          )}
        </>
      }
    >
      {(close) => (
        <>
          {state.rooms.map((r) => (
            <button
              key={r.id}
              role="menuitemradio"
              aria-checked={r.id === state.selectedRoomId}
              class="menu-item"
              onClick={() => {
                close();
                if (r.id !== state.selectedRoomId) void run({ type: "room.select", roomId: r.id });
              }}
            >
              <RoomBadge id={r.id} name={r.name} />
              <span class="menu-text">{r.name}</span>
              <span class="menu-meta">
                <Icon name="people" />
                {r.memberCount}/{r.maxMembers}
              </span>
            </button>
          ))}
          <button
            role="menuitemradio"
            aria-checked={!state.selectedRoomId}
            class="menu-item"
            onClick={() => {
              close();
              if (state.selectedRoomId) void run({ type: "room.select", roomId: null });
            }}
          >
            <RoomBadge />
            <span class="menu-text">{t("app.noRoom")}</span>
          </button>
          <hr class="menu-sep" />
          <button
            role="menuitem"
            class="menu-item"
            onClick={() => {
              close();
              onManage();
            }}
          >
            <span class="menu-icon">
              <Icon name="settings" />
            </span>
            <span class="menu-text">{t("app.manageRooms")}</span>
          </button>
        </>
      )}
    </Flyout>
  );
}
