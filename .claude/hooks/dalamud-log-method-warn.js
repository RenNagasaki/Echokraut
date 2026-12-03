#!/usr/bin/env node
// PostToolUse(Edit|Write) - project hook, advisory only, never blocks.
// Rule: log calls always pass the method name (nameof(Method)), never "".

const MESSAGE =
  'Dalamud convention: a log call passes an empty method name (""). ' +
  "Log calls must always pass nameof(Method); fix it.";

const EMPTY_METHOD_ARG = /_log\.\w+\([^;]*,\s*""\s*[,)]/;
const EMPTY_START_ARG = /\.Start\(\s*""/;

function addedText(input) {
  const parts = [input.new_string, input.content];
  if (Array.isArray(input.edits)) for (const e of input.edits) parts.push(e && e.new_string);
  return parts.filter((p) => typeof p === "string" && p).join("\n");
}

function check(payload) {
  const input = (payload && payload.tool_input) || {};
  const target = input.file_path || "";
  if (!/\.cs$/i.test(target)) return null;
  const text = addedText(input);
  if (EMPTY_METHOD_ARG.test(text) || EMPTY_START_ARG.test(text)) {
    return { hookSpecificOutput: { hookEventName: "PostToolUse", additionalContext: MESSAGE } };
  }
  return null;
}

if (require.main === module) {
  let raw = "";
  process.stdin.on("data", (c) => (raw += c));
  process.stdin.on("end", () => {
    let out = null;
    try {
      out = check(JSON.parse(raw || "{}"));
    } catch {
      out = null; // advisory: an own error never disturbs the edit
    }
    console.log(JSON.stringify(out || {}));
  });
}

module.exports = { check, MESSAGE };
