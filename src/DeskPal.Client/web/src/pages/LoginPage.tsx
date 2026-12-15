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
  // 注册表单是否显示「注册邀请码」：只看最近一次取到的服务器信息，没取到或取失败都不显示。
  const [requireCode, setRequireCode] = useState(false);
  // 提交时才发现服务器要求填写：每次加一，下面的 effect 聚焦输入框。
  const [focusCode, setFocusCode] = useState(0);
  const userNameInput = useRef<HTMLInputElement>(null);
  const passwordInput = useRef<HTMLInputElement>(null);
  const serverField = useRef<HTMLInputElement>(null);
  const codeInput = useRef<HTMLInputElement>(null);
  // 只采用最后一次 server.info 的结果；提交返回的结果更新，也作废还在路上的请求。
  const infoSeq = useRef(0);
  // 上一次取服务器信息用的地址，地址框失去焦点时没变就不再取。
  const infoUrl = useRef("");

  const fetchInfo = async (serverUrl?: string) => {
    const id = ++infoSeq.current;
    const r = await bridge.request({ type: "server.info", serverUrl });
    if (id !== infoSeq.current) return;
    setRequireCode(r.ok && (r.data as { requireSignupInvite?: boolean } | undefined)?.requireSignupInvite === true);
  };

  useEffect(() => {
    bridge.on((m) => {
      if (m.type === "login") {
        setUserName(m.userName);
        setNotice(m.notice ?? null);
        setServer({ url: m.server, shown: m.serverShown });
        if (m.server) {
          (m.userName ? passwordInput : userNameInput).current?.focus();
          infoUrl.current = m.server;
          void fetchInfo();
        } else setServerEditing(true);
      }
    });
    bridge.notify({ type: "ready" });
  }, []);

  // 动态插入的输入框 autoFocus 不生效，展开后在这里聚焦并全选。
  useEffect(() => {
    if (serverEditing) serverField.current?.select();
  }, [serverEditing]);

  useEffect(() => {
    if (focusCode) codeInput.current?.focus();
  }, [focusCode]);

  /** 展开时提交的地址：主机为空是空串；写了别的协议原样提交，由宿主报格式错误。收起时为 undefined，宿主用已保存的地址。 */
  const typedServer = () => {
    if (!serverEditing) return undefined;
    const trimmed = host.trim();
    return !trimmed || trimmed.includes("://") ? trimmed : scheme + trimmed;
  };

  // 地址改完、离开输入框时重新取一次；输入过程中不取，免得输入框边打字边闪。
  const serverBlur = () => {
    const url = typedServer();
    if (!url || url === infoUrl.current) return;
    infoUrl.current = url;
    void fetchInfo(url);
  };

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
    const serverUrl = typedServer();
    // 输入框没显示时提交空串（服务器不要求时填了也忽略），已填的内容留在页面里。
    const result = await bridge.request(
      register
        ? { type: "auth.register", userName, password, displayName, signupCode: requireCode ? signupCode : "", serverUrl }
        : { type: "auth.login", userName, password, serverUrl },
    );
    setBusy(false);
    // 提交前宿主会探测地址，结果同时决定输入框显示与否。
    const required = (result.data as { requireSignupInvite?: boolean } | undefined)?.requireSignupInvite;
    if (typeof required === "boolean") {
      infoSeq.current++;
      if (serverUrl) infoUrl.current = serverUrl;
      setRequireCode(required);
      if (!result.ok && register && required && !signupCode.trim()) setFocusCode((n) => n + 1);
    }
    if (!result.ok) setError(result.error ?? t("login.failed"));
  };

  const useLocal = async () => {
    setError(null);
    setBusy(true);
    const result = await bridge.request({ type: "auth.useLocal" });
    // 成功时宿主关闭登录窗口、打开面板。
    if (!result.ok) {
      setBusy(false);
      setError(result.error ?? t("login.failed"));
    }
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
                onBlur={serverBlur}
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
        {register && requireCode && (
          <label>
            {t("login.signupCode")}
            <input
              ref={codeInput}
              value={signupCode}
              maxLength={16}
              spellcheck={false}
              autocomplete="off"
              placeholder={t("login.signupCodeHint")}
              onInput={(e) => setSignupCode(e.currentTarget.value)}
              required
            />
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
        {/* 不登录、只在本机使用：type="button"，不提交表单、不触发 required 校验；提交中禁用。 */}
        <button type="button" class="subtle local-entry" title={t("login.useLocalTip")} disabled={busy} onClick={useLocal}>
          {t("login.useLocal")}
        </button>
      </form>
    </div>
  );
}
