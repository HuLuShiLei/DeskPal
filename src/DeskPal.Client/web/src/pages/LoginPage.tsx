import { useEffect, useRef, useState } from "preact/hooks";
import type { Bridge } from "../bridge";
import { t } from "../i18n";
import { Icon, TitleBar } from "../ui";

const schemes = ["https://", "http://"] as const;
type Scheme = (typeof schemes)[number];

/** 拆出开头的 http:// 或 https://（不分大小写，忽略开头空格）；没有时协议为 null，原样返回。 */
function splitScheme(text: string): [Scheme | null, string] {
  const hit = /^\s*(https?):\/\//i.exec(text);
  return hit ? [`${hit[1].toLowerCase()}://` as Scheme, text.slice(hit[0].length)] : [null, text];
}

export function LoginPage({ bridge }: { bridge: Bridge }) {
  const [register, setRegister] = useState(false);
  const [userName, setUserName] = useState("");
  const [password, setPassword] = useState("");
  const [displayName, setDisplayName] = useState("");
  const [signupCode, setSignupCode] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  // 服务器：有已保存的地址时收起成一行，单击「更改」后原地换成输入框，不再收起；没有已保存的地址时直接显示输入框。
  // null：宿主的 login 消息还没到，服务器一块先不画，免得首帧闪出一行空的「服务器 更改」。
  const [server, setServer] = useState<{ url: string; shown: string } | null>(null);
  const [serverEditing, setServerEditing] = useState(false);
  // 展开后协议在左侧下拉里，主机输入框只放其余部分（主机、端口、路径）。
  const [scheme, setScheme] = useState<Scheme>("https://");
  const [host, setHost] = useState("");
  const userNameInput = useRef<HTMLInputElement>(null);
  const passwordInput = useRef<HTMLInputElement>(null);
  const serverField = useRef<HTMLInputElement>(null);

  useEffect(() => {
    bridge.on((m) => {
      if (m.type === "login") {
        setUserName(m.userName);
        setNotice(m.notice ?? null);
        setServer({ url: m.server, shown: m.serverShown });
        if (m.server) (m.userName ? passwordInput : userNameInput).current?.focus();
        else setServerEditing(true);
      }
    });
    bridge.notify({ type: "ready" });
  }, []);

  // 动态插入的输入框 autoFocus 不生效，展开后在这里聚焦并全选。
  useEffect(() => {
    if (serverEditing) serverField.current?.select();
  }, [serverEditing]);

  const editServer = () => {
    const [savedScheme, rest] = splitScheme(server?.url ?? "");
    setScheme(savedScheme ?? "https://");
    setHost(rest);
    setServerEditing(true);
  };

  // 粘贴或输入完整的 http:// / https:// 时，把协议移到下拉里。
  const inputHost = (input: HTMLInputElement) => {
    const [typed, rest] = splitScheme(input.value);
    if (typed) {
      setScheme(typed);
      input.value = rest;
      input.setSelectionRange(rest.length, rest.length);
    }
    setHost(input.value);
  };


  const submit = async (e: Event) => {
    e.preventDefault();
    setError(null);
    setBusy(true);
    // 收起时不带 serverUrl，宿主用已保存的地址。展开时：主机为空提交空串；写了别的协议原样提交，由宿主报格式错误。
    const trimmed = host.trim();
    const serverUrl = !serverEditing ? undefined : !trimmed || trimmed.includes("://") ? trimmed : scheme + trimmed;
    const result = await bridge.request(
      register
        ? { type: "auth.register", userName, password, displayName, signupCode, serverUrl }
        : { type: "auth.login", userName, password, serverUrl },
    );
    setBusy(false);
    if (!result.ok) setError(result.error ?? t("login.failed"));
  };

  return (
    <div class="window">
      <div class="chrome">
        <TitleBar bridge={bridge} title={register ? t("login.registerTitle") : t("login.title")} />
      </div>
      <form class="login" onSubmit={submit}>
        <div class="login-brand">
          <span class="app-mark large" aria-hidden="true">
            D
          </span>
          <h1>DeskPal</h1>
          <p class="hint-text">{t("login.tagline")}</p>
        </div>
        <div class="segmented" role="tablist">
          <button type="button" role="tab" aria-selected={!register} onClick={() => setRegister(false)}>
            {t("login.login")}
          </button>
          <button type="button" role="tab" aria-selected={register} onClick={() => setRegister(true)}>
            {t("login.register")}
          </button>
        </div>
        {serverEditing ? (
          <div class="login-field">
            <label for="login-server">{t("login.serverAddress")}</label>
            <div class="address-input">
              <select aria-label={t("login.serverProtocol")} value={scheme} onChange={(e) => setScheme(e.currentTarget.value as Scheme)}>
                {schemes.map((s) => (
                  <option key={s} value={s}>
                    {s}
                  </option>
                ))}
              </select>
              <input
                id="login-server"
                ref={serverField}
                value={host}
                placeholder={t("login.serverPlaceholder")}
                spellcheck={false}
                autocomplete="off"
                onInput={(e) => inputHost(e.currentTarget)}
              />
            </div>
          </div>
        ) : (
          server && (
            <div class="login-server">
              <span>{t("login.server")}</span>
              <span class="login-server-value" title={server.url}>
                {server.shown}
              </span>
              <button type="button" class="subtle" disabled={busy} onClick={editServer}>
                {t("login.serverChange")}
              </button>
            </div>
          )
        )}
        <label>
          {t("login.userName")}
          <input ref={userNameInput} value={userName} autoFocus onInput={(e) => setUserName(e.currentTarget.value)} required />
        </label>
        <label>
          {t("login.password")}
          <input ref={passwordInput} type="password" value={password} onInput={(e) => setPassword(e.currentTarget.value)} required />
        </label>
        {register && (
          <label>
            {t("login.displayName")}
            <input value={displayName} maxLength={20} onInput={(e) => setDisplayName(e.currentTarget.value)} required />
          </label>
        )}
        {register && (
          <label>
            {t("login.signupCode")}
            <input value={signupCode} maxLength={16} placeholder={t("login.signupCodeHint")} onInput={(e) => setSignupCode(e.currentTarget.value)} />
          </label>
        )}
        {notice && !error && (
          <p class="infobar" role="status">
            <Icon name="info" />
            {notice}
          </p>
        )}
        {error && (
          <p class="infobar error" role="alert">
            <Icon name="warning" />
            {error}
          </p>
        )}
        <button type="submit" class="primary wide" disabled={busy}>
          {busy ? t("common.pleaseWait") : register ? t("login.register") : t("login.login")}
        </button>
      </form>
    </div>
  );
}
