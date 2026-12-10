#!/usr/bin/env node
// Self-test for dalamud-log-method-warn.js: runs the hook as Claude Code does
// (JSON on stdin) and checks the JSON it prints. Exit 0 = all green.

const path = require("path");
const { spawnSync } = require("child_process");
const { MESSAGE } = require("./dalamud-log-method-warn.js");

const HOOK = path.join(__dirname, "dalamud-log-method-warn.js");
let failed = 0;

function run(stdin) {
  const r = spawnSync(process.execPath, [HOOK], { input: stdin, encoding: "utf8" });
  return { status: r.status, out: JSON.parse(r.stdout.trim()) };
}

function expect(name, stdin, warns) {
  const { status, out } = run(stdin);
  const got = out.hookSpecificOutput ? out.hookSpecificOutput.additionalContext : null;
  const want = warns ? MESSAGE : null;
  const ok = status === 0 && got === want && (warns ? out.hookSpecificOutput.hookEventName === "PostToolUse" : Object.keys(out).length === 0);
  console.log(`${ok ? "PASS" : "FAIL"}  ${name}`);
  if (!ok) {
    failed++;
    console.log(`      exit ${status}, output ${JSON.stringify(out)}`);
  }
}

const edit = (file, text) => JSON.stringify({ tool_name: "Edit", tool_input: { file_path: file, old_string: "x", new_string: text } });
const write = (file, text) => JSON.stringify({ tool_name: "Write", tool_input: { file_path: file, content: text } });

expect("empty method name as last argument warns", edit("Src/Foo.cs", '_log.Info("loaded", "");'), true);
expect("empty method name in the middle warns", edit("Src/Foo.cs", '_log.Error("failed", "", ex);'), true);
expect("empty name passed to Start warns", write("Src/Foo.cs", 'using var t = _log.Start("");'), true);
expect("empty name in a multi-edit warns", JSON.stringify({ tool_input: { file_path: "a.cs", edits: [{ new_string: "ok();" }, { new_string: '_log.Debug("x", "");' }] } }), true);
expect("upper-case extension is still C#", write("Src/Foo.CS", '_log.Warn("w", "");'), true);
expect("nameof passes", edit("Src/Foo.cs", '_log.Info("loaded", nameof(Load));'), false);
expect("non-empty string literal passes", edit("Src/Foo.cs", '_log.Info("loaded", "Load");'), false);
expect("empty string as the only argument passes", edit("Src/Foo.cs", '_log.Info("");'), false);
expect("empty argument after the statement end passes", edit("Src/Foo.cs", '_log.Info("a", nameof(A)); Call(x, "");'), false);
expect("non-C# file passes", edit("README.md", '_log.Info("loaded", "");'), false);
expect("missing file path passes", JSON.stringify({ tool_input: { content: '_log.Info("a", "");' } }), false);
expect("broken JSON fails open", "{not json", false);
expect("empty stdin fails open", "", false);

if (failed) {
  console.log(`\n${failed} test(s) failed`);
  process.exit(1);
}
console.log("\nall tests passed");
