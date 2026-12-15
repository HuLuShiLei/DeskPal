import { useEffect, useRef, useState } from "preact/hooks";
import type { CommandResult, SignupInviteFailure, SignupInviteItem, SignupInviteStatus } from "../bridge";
import { useHost } from "../host";
import { t } from "../i18n";
import { Icon, Section } from "../ui";

/** 服务器每种筛选最多返回这么多条，满了在列表下提示。 */
const listLimit = 100;

/** 整页只剩一条提示：disabled 服务器已关闭注册邀请码，notAdmin 已不是管理员。 */
type Blocked = { reason: "disabled" | "notAdmin"; text: string };

const failureOf = (r: CommandResult) => (r.data as { reason?: SignupInviteFailure } | undefined)?.reason;

/**
 * 注册邀请码页，只有管理员、且服务器要求注册邀请码时出现在左侧导航。
 * 列表不在 PanelState 里，按筛选向宿主要；生成和作废返回「未使用」列表。每次打开都从「未使用」开始。
 */
export function SignupInvitesPage() {
  const { bridge, run, ask, toast } = useHost();
  const [filter, setFilter] = useState<SignupInviteStatus>("unused");
  const [items, setItems] = useState<SignupInviteItem[] | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [blocked, setBlocked] = useState<Blocked | null>(null);
  // 连续切换时只采用最后一次请求的结果；生成、作废换列表时也作废还在路上的请求。
  const latest = useRef(0);

  /** disabled、notAdmin 换成整页提示，返回 true；其他失败交给调用方。 */
  const block = (r: CommandResult) => {
    const reason = failureOf(r);
    if (reason !== "disabled" && reason !== "notAdmin") return false;
    latest.current++;
    setBlocked({ reason, text: r.error ?? t("common.failed") });
    return true;
  };

  const load = async (status: SignupInviteStatus) => {
    const id = ++latest.current;
    setBusy(true);
    const r = await bridge.request({ type: "signupInvites.list", status });
    if (id !== latest.current) return;
    setBusy(false);
    if (r.ok) {
      setItems(r.data as SignupInviteItem[]);
      setError(null);
    } else if (!block(r)) {
      setItems(null);
      setError(r.error ?? t("common.failed"));
    }
  };

  useEffect(() => {
    void load("unused");
  }, []);

  /** 生成、作废之后：显示返回的「未使用」列表。 */
  const showUnused = (list: SignupInviteItem[]) => {
    latest.current++;
    setBusy(false);
    setError(null);
    setFilter("unused");
    setItems(list);
  };

  const select = (status: SignupInviteStatus) => {
    // 加载失败时再次单击当前这一项也重试。
    if (status === filter && !error) return;
    setFilter(status);
    void load(status);
  };

  const create = async () => {
    const r = await bridge.request({ type: "signupInvites.create" });
    if (!r.ok) {
      if (!block(r)) toast(r.error ?? t("common.failed"), true);
      return;
    }
    const data = r.data as { code: string; message: string; items: SignupInviteItem[] };
    showUnused(data.items);
    await ask({ title: t("signup.createdTitle"), highlight: data.code, message: data.message, okText: t("common.gotIt"), cancelText: null });
  };

  const revoke = async (code: string) => {
    const a = await ask({ title: t("signup.revokeTitle"), message: t("signup.revokeMessage", { code }), okText: t("signup.revoke"), danger: true });
    if (!a.ok) return;
    const r = await bridge.request({ type: "signupInvites.revoke", code });
    if (r.ok) {
      toast(t("signup.revoked"));
      showUnused(r.data as SignupInviteItem[]);
    } else if (!block(r)) {
      toast(r.error ?? t("common.failed"), true);
      // 码刚被人用掉：重新取当前筛选，这一行会从「未使用」消失。
      if (failureOf(r) === "used") void load(filter);
    }
  };

  if (blocked) {
    return (
      <Section title={t("signup.title")}>
        <p class={blocked.reason === "notAdmin" ? "infobar error" : "infobar"} role={blocked.reason === "notAdmin" ? "alert" : "status"}>
          <Icon name={blocked.reason === "notAdmin" ? "warning" : "info"} />
          {blocked.text}
        </p>
      </Section>
    );
  }

  return (
    <Section
      title={t("signup.title")}
      aside={
        <div class="section-actions">
          <button class="primary" onClick={create}>
            <Icon name="add" />
            {t("signup.create")}
          </button>
        </div>
      }
    >
      <p class="hint-text">{t("signup.desc")}</p>
      <div class="segmented signup-filter" role="tablist" aria-label={t("signup.title")}>
        {(["unused", "used"] as const).map((s) => (
          <button key={s} type="button" role="tab" aria-selected={filter === s} onClick={() => select(s)}>
            {t(s === "unused" ? "signup.unused" : "signup.used")}
          </button>
        ))}
      </div>
      <div class={busy ? "signup-list busy" : "signup-list"} aria-busy={busy} inert={busy}>
        {error && (
          <p class="infobar error" role="alert">
            <Icon name="warning" />
            {error}
          </p>
        )}
        {items && items.length === 0 && (
          <p class="infobar">
            <Icon name="info" />
            {t(filter === "unused" ? "signup.emptyUnused" : "signup.emptyUsed")}
          </p>
        )}
        {items && items.length > 0 && (
          <ul class="card flush list-card">
            {items.map((i) => (
              <li key={i.code} class={i.used ? "card-row used" : "card-row"}>
                <div class="row-main">
                  <p class="row-title invite-code selectable">{i.code}</p>
                  <p class="sub" title={i.text}>
                    {i.text}
                  </p>
                </div>
                {!i.used && (
                  <>
                    <button class="icon-button" title={t("signup.copy")} aria-label={t("signup.copyName", { code: i.code })} onClick={() => run({ type: "signupInvites.copy", code: i.code }, t("signup.copied"))}>
                      <Icon name="copy" />
                    </button>
                    <button class="subtle danger" aria-label={t("signup.revokeName", { code: i.code })} onClick={() => revoke(i.code)}>
                      {t("signup.revoke")}
                    </button>
                  </>
                )}
              </li>
            ))}
          </ul>
        )}
        {items && items.length >= listLimit && <p class="hint-text">{t("signup.limit")}</p>}
      </div>
    </Section>
  );
}
