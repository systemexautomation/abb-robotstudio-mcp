/**
 * ABB RobotStudio MCP Server — Systemex RAPID programming standard
 *
 * - STANDARD_ENABLED: ABB_RAPID_STANDARD=systemex (default) or off.
 * - STANDARD_INSTRUCTIONS: short summary sent as the MCP server instructions.
 * - readStandardDocument(): full text of docs/STANDARD_RAPID.md (MCP resource).
 * - STANDARD_RULES: docs/rapid-standard.json, the rules shared with Jalon (git-plc): prefixes,
 *   patterns, limits. Shared test cases: docs/rapid-standard-cases.json.
 * - checkRapidNaming(code): naming warnings (used by rs_validate_rapid).
 */

import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

export const STANDARD_URI = "rapid-standard://systemex";

export const STANDARD_ENABLED =
  (process.env.ABB_RAPID_STANDARD ?? "systemex").trim().toLowerCase() !== "off";

export const STANDARD_INSTRUCTIONS = `RAPID written or modified with this server follows the Systemex RAPID standard (full text: resource ${STANDARD_URI}, in French; read it before writing RAPID).
Summary:
- Modules written by Systemex: sxl + PascalCase (sxlMain). Third-party modules keep their name.
- Routines: PROC pr + PascalCase, FUNC fc, TRAP tr; commands Cnn_Name; entry point main; LOCAL when used by one module only.
- Data type prefixes: bool b, num/dnum n, string str, clock clk, robtarget rt, jointtarget jt, wobjdata wo, tooldata t, speeddata v, intnum int; other types no prefix.
- Module-level data (PERS, VAR, TASK PERS, LOCAL or not): g_ + type prefix (g_nTakenSeq, g_Box). Never g_ inside a routine. No other underscore in data names.
- Full names, no abbreviation or redundancy (nStation, not s; nLayers, not NrOfLayers).
- Constants: UPPER_CASE (codes FAMnnn_NAME, settings NAME); motion constants (robtarget, jointtarget, speeddata, zonedata, tooldata, wobjdata) use type prefix + PascalCase without g_ (rtHome, vPusher, z500).
- Signals: di/do/gi/go/ai/ao + PascalCase.
- Comments in English; module and routine headers required; names max 32 characters, string literals max 80.
- Names read or called from outside RAPID (FlexPendant app, RWS client, SYS.cfg event routines, untouched third-party modules, names built in strings) keep their name unless the outside is changed too. Renaming existing code must not change behaviour.
rs_validate_rapid reports naming warnings in its "naming" list.`;

function readDoc(file: string): string | null {
  const here = dirname(fileURLToPath(import.meta.url));
  for (const p of [join(here, "..", "docs", file), join(here, "docs", file)]) {
    try { return readFileSync(p, "utf8"); } catch { /* try next */ }
  }
  return null;
}

export function readStandardDocument(): string {
  return readDoc("STANDARD_RAPID.md") ?? STANDARD_INSTRUCTIONS;
}

/** Rules of docs/rapid-standard.json (schema 1). Values only: the checks themselves are in this file. */
export interface StandardRules {
  schema: number;
  version: string;
  limits: { name: number; string: number };
  modules: { prefix: string };
  routines: { prefixes: Record<string, string>; entry: string; command: string };
  data: { module_prefix: string; type_prefixes: Record<string, string> };
  constants: { pattern: string; motion_prefixes: Record<string, string>; zone_pattern: string };
  headers: { module: string[]; routine: string[]; parameters: string; return: string };
  signals: { prefixes: Record<string, string> };
  rules: string[];
}

export const SUPPORTED_SCHEMA = 1;

function loadRules(): StandardRules {
  const text = readDoc("rapid-standard.json");
  if (text === null) throw new Error("docs/rapid-standard.json not found (Systemex RAPID standard)");
  const rules = JSON.parse(text) as StandardRules;
  if (rules.schema !== SUPPORTED_SCHEMA) {
    throw new Error(`docs/rapid-standard.json: schema ${rules.schema}, this server reads schema ${SUPPORTED_SCHEMA}`);
  }
  return rules;
}

export const STANDARD_RULES: StandardRules = loadRules();

export interface NamingWarning {
  line: number;
  name: string;
  rule: string;
  message: string;
}

const R = STANDARD_RULES;
const TYPE_PREFIX = R.data.type_prefixes;
const MOTION_CONST_PREFIX = R.constants.motion_prefixes;
const G = R.data.module_prefix;
const COMMAND = new RegExp(R.routines.command);
const CONST_CASE = new RegExp(R.constants.pattern);
const ZONE = new RegExp(R.constants.zone_pattern);
const MAX_NAME = R.limits.name;
const MAX_STRING = R.limits.string;

const fieldRe = (f: string) => new RegExp("\\b" + f + "\\s*:", "i");
const isComment = (line: string) => line.trim().startsWith("!");

/** Header fields missing from the module header (comment lines right after MODULE). */
function missingModuleHeader(lines: string[], i: number): string[] {
  let text = "";
  for (let j = i + 1; j < lines.length && (isComment(lines[j]) || !lines[j].trim()); j++) text += " " + lines[j];
  return R.headers.module.filter((f) => !fieldRe(f).test(text));
}

/** Header fields missing from the routine header (comment lines right above the routine). */
function missingRoutineHeader(lines: string[], i: number, kind: string, hasParams: boolean): string[] {
  let text = "";
  let k = i - 1;
  while (k >= 0 && !lines[k].trim()) k--;
  for (; k >= 0 && isComment(lines[k]); k--) text = lines[k] + " " + text;
  const fields = [...R.headers.routine];
  if (hasParams) fields.push(R.headers.parameters);
  if (kind === "FUNC") fields.push(R.headers.return);
  return fields.filter((f) => !fieldRe(f).test(text));
}

/** Parameters between the parentheses of a routine declaration (may span several lines). */
function routineHasParams(lines: string[], i: number): boolean {
  let text = "";
  for (let j = i; j < lines.length && j < i + 30; j++) {
    text += " " + cleanLine(lines[j]).code;
    if (text.includes(")")) break;
  }
  const open = text.indexOf("(");
  const close = text.indexOf(")");
  return open >= 0 && close > open && text.slice(open + 1, close).trim() !== "";
}

/** Removes comments and replaces string contents with spaces (keeps columns); returns string literals too. */
function cleanLine(line: string): { code: string; strings: string[] } {
  let code = "";
  const strings: string[] = [];
  let inString = false;
  let current = "";
  for (let i = 0; i < line.length; i++) {
    const c = line[i];
    if (inString) {
      if (c === '"') {
        if (line[i + 1] === '"') { current += '"'; i++; code += "  "; continue; }
        inString = false; strings.push(current); current = ""; code += '"'; continue;
      }
      current += c; code += " "; continue;
    }
    if (c === '"') { inString = true; code += '"'; continue; }
    if (c === "!") break;
    code += c;
  }
  if (inString) strings.push(current);
  return { code, strings };
}

function hasPrefix(name: string, prefix: string): boolean {
  return name.startsWith(prefix) && /[A-Z0-9]/.test(name.charAt(prefix.length));
}

function checkData(name: string, type: string, isModule: boolean, line: number, out: NamingWarning[]) {
  const t = type.toLowerCase();
  const prefix = TYPE_PREFIX[t];
  if (isModule) {
    if (!name.startsWith(G)) {
      out.push({ line, name, rule: "g_", message: `module data '${name}' (${type}) should start with ${G} (${G}${prefix ?? ""}...)` });
      return;
    }
    const rest = name.slice(G.length);
    if (prefix ? !hasPrefix(rest, prefix) : !/^[A-Z]/.test(rest)) {
      out.push({ line, name, rule: "type-prefix", message: prefix
        ? `module data '${name}' (${type}) should be ${G}${prefix} + PascalCase`
        : `module data '${name}' (${type}, no type prefix) should be ${G} + PascalCase` });
    }
    if (rest.includes("_")) out.push({ line, name, rule: "underscore", message: `data '${name}': no underscore other than ${G}` });
  } else {
    if (name.startsWith(G)) {
      out.push({ line, name, rule: "g_", message: `'${name}' is declared in a routine: no ${G}` });
      return;
    }
    if (prefix && !hasPrefix(name, prefix)) {
      out.push({ line, name, rule: "type-prefix", message: `'${name}' (${type}) should be ${prefix} + PascalCase` });
    }
    if (name.includes("_")) out.push({ line, name, rule: "underscore", message: `data '${name}': no underscore` });
  }
}

function checkConst(name: string, type: string, line: number, out: NamingWarning[]) {
  const motion = MOTION_CONST_PREFIX[type.toLowerCase()];
  if (motion) {
    const ok = type.toLowerCase() === "zonedata" ? ZONE.test(name) : hasPrefix(name, motion) && !name.includes("_");
    if (!ok) out.push({ line, name, rule: "motion-const", message: `motion constant '${name}' (${type}) should be ${motion} + PascalCase, without ${G}` });
  } else if (!CONST_CASE.test(name)) {
    out.push({ line, name, rule: "const-case", message: `constant '${name}' should be UPPER_CASE` });
  }
}

/**
 * Naming warnings for the Systemex RAPID standard. Heuristic: does not know names imposed from
 * outside RAPID (FlexPendant apps, SYS.cfg event routines, third-party modules).
 */
export function checkRapidNaming(code: string): NamingWarning[] {
  const out: NamingWarning[] = [];
  const lines = code.split(/\r?\n/);
  let inRoutine = false;
  let inRecord = false;
  let header: { text: string; line: number } | null = null;

  const checkLength = (name: string, line: number) => {
    if (name.length > MAX_NAME) out.push({ line, name, rule: "length", message: `'${name}' has ${name.length} characters (max ${MAX_NAME})` });
  };

  const checkParams = (text: string, line: number) => {
    const open = text.indexOf("(");
    const close = text.lastIndexOf(")");
    if (open < 0 || close < open) return;
    for (const part of text.slice(open + 1, close).split(/[,|\\]/)) {
      const m = /^\s*(?:INOUT\s+|VAR\s+|PERS\s+)?(\w+)\s+(\w+)\s*(?:\{[^}]*\})?\s*$/i.exec(part);
      if (!m || m[1].toLowerCase() === "switch") continue;
      checkLength(m[2], line);
      checkData(m[2], m[1], false, line, out);
    }
  };

  for (let i = 0; i < lines.length; i++) {
    const lineNum = i + 1;
    const { code: c, strings } = cleanLine(lines[i]);
    for (const s of strings) {
      if (s.length > MAX_STRING) out.push({ line: lineNum, name: s.slice(0, 20) + "...", rule: "string-length", message: `string literal of ${s.length} characters (max ${MAX_STRING})` });
    }

    if (header) {
      header.text += " " + c;
      if (c.includes(")")) { checkParams(header.text, header.line); header = null; }
      continue;
    }
    if (/^\s*ENDRECORD\b/i.test(c)) { inRecord = false; continue; }
    if (inRecord) continue;
    let m: RegExpExecArray | null;

    if ((m = /^\s*MODULE\s+(\w+)/i.exec(c))) {
      checkLength(m[1], lineNum);
      const mp = R.modules.prefix;
      if (!hasPrefix(m[1], mp)) out.push({ line: lineNum, name: m[1], rule: "module", message: `module '${m[1]}': ${mp} + PascalCase for a Systemex module (third-party modules keep their name)` });
      const missing = missingModuleHeader(lines, i);
      if (missing.length) out.push({ line: lineNum, name: m[1], rule: "module-header", message: `module '${m[1]}': header without ${missing.join(", ")} (module header required)` });
      continue;
    }
    if ((m = /^\s*(?:LOCAL\s+)?RECORD\s+(\w+)/i.exec(c))) { inRecord = true; continue; }
    if ((m = /^\s*(?:LOCAL\s+)?(PROC|TRAP)\s+(\w+)/i.exec(c)) || (m = /^\s*(?:LOCAL\s+)?(FUNC)\s+\w+\s+(\w+)/i.exec(c))) {
      const kind = m[1].toUpperCase();
      const name = m[2];
      inRoutine = true;
      checkLength(name, lineNum);
      const prefix = R.routines.prefixes[kind];
      const isCommand = COMMAND.test(name);
      if (name !== R.routines.entry && !isCommand && !hasPrefix(name, prefix)) {
        out.push({ line: lineNum, name, rule: "routine-prefix", message: `${kind} '${name}' should be ${prefix} + PascalCase (or Cnn_Name for a command, ${R.routines.entry} for the entry point)` });
      }
      const missing = missingRoutineHeader(lines, i, kind, kind !== "TRAP" && routineHasParams(lines, i));
      if (missing.length) out.push({ line: lineNum, name, rule: "routine-header", message: `${kind} '${name}': header without ${missing.join(", ")} (routine header required)` });
      if (kind !== "TRAP") {
        if (c.includes("(") && !c.includes(")")) header = { text: c, line: lineNum };
        else checkParams(c, lineNum);
      }
      continue;
    }
    if (/^\s*END(PROC|FUNC|TRAP)\b/i.test(c)) { inRoutine = false; continue; }
    if ((m = /^\s*(?:LOCAL\s+|TASK\s+)?(PERS|VAR|CONST)\s+(\w+)\s+(\w+)/i.exec(c))) {
      const kind = m[1].toUpperCase();
      const type = m[2];
      const name = m[3];
      checkLength(name, lineNum);
      if (kind === "CONST") checkConst(name, type, lineNum, out);
      else checkData(name, type, !inRoutine, lineNum, out);
    }
  }
  return out;
}

/**
 * Signal names of an EIO.cfg file (topic EIO_SIGNAL): di/do/gi/go/ai/ao + PascalCase, by signal type.
 * A signal exchanged with a PLC keeps the name agreed with the PLC programmer (ignore the warning).
 */
export function checkEioSignals(cfg: string): NamingWarning[] {
  const out: NamingWarning[] = [];
  const byType: Record<string, string> = {};
  for (const [prefix, type] of Object.entries(R.signals.prefixes)) byType[type.toUpperCase()] = prefix;
  const lines = cfg.split(/\r?\n/);
  let topic = "";
  for (let i = 0; i < lines.length; i++) {
    const start = i + 1;
    let text = lines[i];
    while (text.trimEnd().endsWith("\\") && i + 1 < lines.length) {
      text = text.trimEnd().slice(0, -1) + " " + lines[++i];
    }
    const t = text.trim();
    if (!t || t.startsWith("#")) continue;
    const topicMatch = /^([A-Za-z0-9_]+):\s*$/.exec(t);
    if (topicMatch) { topic = topicMatch[1].toUpperCase(); continue; }
    if (topic !== "EIO_SIGNAL" || !t.startsWith("-Name")) continue;
    const name = /-Name\s+"([^"]*)"/.exec(t);
    const type = /-SignalType\s+"([^"]*)"/.exec(t);
    if (!name || !type) continue;
    const prefix = byType[type[1].toUpperCase()];
    if (prefix && !hasPrefix(name[1], prefix)) {
      out.push({ line: start, name: name[1], rule: "signal-prefix", message: `signal '${name[1]}' (${type[1]}) should be ${prefix} + PascalCase (a signal agreed with the PLC programmer keeps its name)` });
    }
  }
  return out;
}
