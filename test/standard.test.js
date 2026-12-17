import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { checkEioSignals, checkRapidNaming, readStandardDocument, STANDARD_INSTRUCTIONS, STANDARD_RULES } from "../dist/rapid-standard.js";

const rules = (code) => checkRapidNaming(code).map((w) => `${w.rule}:${w.name}`);

// Cases shared with Jalon (git-plc): both checkers must give the same warnings, in the same order.
const shared = JSON.parse(readFileSync(new URL("../docs/rapid-standard-cases.json", import.meta.url), "utf8"));

for (const c of shared.cases) {
  test(`shared case: ${c.name}`, () => {
    assert.deepEqual(rules(c.code), c.expected);
  });
}

for (const c of shared.eio_cases) {
  test(`shared EIO case: ${c.name}`, () => {
    assert.deepEqual(checkEioSignals(c.cfg).map((w) => `${w.rule}:${w.name}`), c.expected);
  });
}

test("every rule of the shared cases is declared in rapid-standard.json", () => {
  const used = new Set([...shared.cases, ...shared.eio_cases].flatMap((c) => c.expected.map((x) => x.slice(0, x.indexOf(":")))));
  for (const r of used) assert.ok(STANDARD_RULES.rules.includes(r), r);
});

test("rapid-standard.json has a version and the schema this server reads", () => {
  assert.equal(STANDARD_RULES.schema, 1);
  assert.match(STANDARD_RULES.version, /^\d+\.\d+$/);
  assert.equal(STANDARD_RULES.limits.name, 32);
});

test("the full document and the summary are available", () => {
  assert.match(readStandardDocument(), /# Standard de programmation RAPID/);
  assert.match(STANDARD_INSTRUCTIONS, /rapid-standard:\/\/systemex/);
});
