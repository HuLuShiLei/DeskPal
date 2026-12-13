// node --test .github/scripts/*.test.mjs
import assert from "node:assert/strict";
import { test } from "node:test";
import { ruleName } from "./rule-names.mjs";

test("英文名原样写入，不加 names", () => {
  assert.deepEqual(ruleName("Hollow Game"), { name: "Hollow Game" });
  assert.deepEqual(ruleName("  BazPlayer "), { name: "BazPlayer" });
});

test("中文名从半角括号取英文名", () => {
  assert.deepEqual(ruleName("雀魂麻将(MahjongSoul)"), { name: "雀魂麻将", names: { en: "MahjongSoul" } });
});

test("中文名从全角括号取英文名，去掉多余空格", () => {
  assert.deepEqual(ruleName("Foo 编辑器 （ Foo Edit ）"), { name: "Foo 编辑器", names: { en: "Foo Edit" } });
});

test("中文名取不到英文名时返回 null", () => {
  assert.equal(ruleName("西游"), null);
  assert.equal(ruleName("西游（网页版）"), null);
  assert.equal(ruleName("西游(2024)"), null);
  assert.equal(ruleName("MahjongSoul(雀魂)"), null);
});
