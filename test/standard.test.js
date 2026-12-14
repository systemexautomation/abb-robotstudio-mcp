import test from "node:test";
import assert from "node:assert/strict";
import { checkRapidNaming, readStandardDocument, STANDARD_INSTRUCTIONS } from "../dist/rapid-standard.js";

const rules = (code) => checkRapidNaming(code).map((w) => `${w.rule}:${w.name}`);

test("code that follows the standard gives no warning", () => {
  const code = `
MODULE sxlMain
    CONST robtarget rtHome:=[[0,0,0],[1,0,0,0],[0,0,0,0],[9E9,9E9,9E9,9E9,9E9,9E9]];
    CONST speeddata vPusher:=[200,500,5000,1000];
    CONST zonedata z500:=[FALSE,500,600,600,60,600,60];
    CONST num ALM070_PICK:=70;
    PERS num g_nTakenSeq:=0;
    PERS boxdata g_Box:=[0,0,0];
    VAR wzstationary g_WzAtHome;
    RECORD boxdata
        num Length;
        num width_mm;
    ENDRECORD
    PROC main()
        prWriteToLog "start";
    ENDPROC
    LOCAL PROC prWriteToLog(string strText)
        VAR num nStation;
        VAR bool bTimeOut;
    ENDPROC
    FUNC num fcWaitBox(num nStation,
                       \\switch Wait)
        RETURN nStation;
    ENDFUNC
    PROC C91_GoHome()
    ENDPROC
    TRAP trCollision
    ENDTRAP
ENDMODULE`;
  assert.deepEqual(rules(code), []);
});

test("legacy names are reported", () => {
  const code = `
MODULE Settings
    CONST robtarget pHome:=[[0,0,0],[1,0,0,0],[0,0,0,0],[9E9,9E9,9E9,9E9,9E9,9E9]];
    CONST num MaxStack:=3;
    PERS num TakenSeq:=0;
    PERS num g_numEcho:=0;
    PERS string g_strRecipe_Name:="";
    PROC PickFeeder(num s)
        VAR num g_nLocal;
        VAR bool TimeOut;
    ENDPROC
    FUNC num WaitBox()
        RETURN 0;
    ENDFUNC
    TRAP trpIOUpdate
    ENDTRAP
ENDMODULE`;
  assert.deepEqual(rules(code), [
    "module:Settings",
    "motion-const:pHome",
    "const-case:MaxStack",
    "g_:TakenSeq",
    "type-prefix:g_numEcho",
    "underscore:g_strRecipe_Name",
    "routine-prefix:PickFeeder",
    "type-prefix:s",
    "g_:g_nLocal",
    "type-prefix:TimeOut",
    "routine-prefix:WaitBox",
    "routine-prefix:trpIOUpdate",
  ]);
});

test("names over 32 characters and strings over 80 characters are reported", () => {
  const long = "prThisRoutineNameIsMuchTooLongForRapid";
  const text = "x".repeat(81);
  const code = `MODULE sxlTest\n    PROC ${long}()\n        TPWrite "${text}";\n    ENDPROC\nENDMODULE`;
  const r = rules(code);
  assert.ok(r.includes(`length:${long}`));
  assert.ok(r.some((x) => x.startsWith("string-length:")));
});

test("comments and string contents are ignored", () => {
  const code = `MODULE sxlTest\n    ! PERS num BadName:=0;\n    PROC prTest()\n        TPWrite "VAR num BadName;";\n    ENDPROC\nENDMODULE`;
  assert.deepEqual(rules(code), []);
});

test("the full document and the summary are available", () => {
  assert.match(readStandardDocument(), /# Standard de programmation RAPID/);
  assert.match(STANDARD_INSTRUCTIONS, /rapid-standard:\/\/systemex/);
});
