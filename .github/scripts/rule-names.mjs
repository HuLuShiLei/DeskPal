// 候选写进 builtin-rules.json 时的名称：name 含中文就必须带 names.en（BuiltinRulesTests.Chinese_names_have_an_english_name）。
// 中文名只能从「中文名(英文名)」「中文名（英文名）」的括号里取英文名，取不到的返回 null，由调用方改为人工确认。

// 和 BuiltinRulesTests 的判断一致：U+3400–U+9FFF。
const cjk = /[\u3400-\u9fff]/;
const latin = /[A-Za-z]/;
const trailingParen = /^(.*?)\s*[(（]\s*([^()（）]+?)\s*[)）]\s*$/;

export const hasChinese = (s) => cjk.test(s);

/**
 * 把候选的显示名转成规则的 name / names。
 * @param {string} raw 候选的名称（为空时用进程名）
 * @returns {{ name: string, names?: { en: string } } | null} 中文名取不到英文名时返回 null
 */
export function ruleName(raw) {
  const name = String(raw ?? "").trim();
  if (!hasChinese(name)) return { name };
  const m = trailingParen.exec(name);
  if (!m) return null;
  const [, zh, en] = m;
  if (!hasChinese(zh) || hasChinese(en) || !latin.test(en)) return null;
  return { name: zh.trim(), names: { en: en.trim() } };
}
