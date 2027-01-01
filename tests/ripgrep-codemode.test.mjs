import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createContext,runInContext} from 'node:vm';
import {brotliDecompressSync} from 'node:zlib';
import {test} from 'node:test';
const root=new URL('../src/MiniRP.Core/',import.meta.url);
const read=name=>readFileSync(new URL(name,root),'utf8');
const interpreter=brotliDecompressSync(readFileSync(new URL('Vendor/psychoscript.js.br',root))).toString();
function run(code,respond){
 const context=createContext({payload:JSON.stringify({code,skills:{}})}, {codeGeneration:{strings:false,wasm:false},microtaskMode:'afterEvaluate'});
 const evaluate=script=>runInContext(script,context,{timeout:5000});
 const prelude=['Vendor/guest-streams.js','Vendor/stream-helpers.js','Storage/Binary.js','Patch.js','SkillClient.js'].map(read).join('\n');
 const library=['Storage/Expressions.js','Storage/Library.js'].map(read).join('\n');
 evaluate(interpreter+'\nconst __minirpPatchSource = '+JSON.stringify(prelude)+
  ';\nconst __minirpLibrarySource = '+JSON.stringify(library)+
  ';\nconst __minirpTaskSource = '+JSON.stringify(read('TaskClient.js'))+';\n'+read('CodeModeBootstrap.js'));
 evaluate('__minirp.start("fixture",payload)');
 const poll=()=>JSON.parse(evaluate('__minirp.poll("fixture")'));
 const event=poll();
 if(!respond)return event;
 assert.equal(event.error,undefined);
 const request=event.requests[0];
 context.response=JSON.stringify({id:request.id,result:respond(request)});
 evaluate('__minirp.reply("fixture",response)');
 return poll();
}
test('PsychoScript returns lines outside a multiline match',()=>{
 const result=run('return (await api.Ripgrep.search({string:"head\\na\\nb\\nend",pattern:"a\\nb",before:1,after:1})).matches[0]');
 assert.equal(result.error,undefined);
 assert.deepEqual(result.result.before,['head']);
 assert.deepEqual(result.result.after,['end']);
});
test('PsychoScript forwards binary selectors and decodes remote matches',()=>{
 const result=run(`const hit=await api.Ripgrep.search({asset:"minirp://assets/fixture/source",pattern:new Uint8Array([0,128,255])});
 return hit.matches[0].match.toBase64()`, request=>{
  assert.equal(request.skill,'Ripgrep');
  assert.deepEqual(request.args.pattern,{$minirpBinary:"bytes",base64:"AID/"});
  return {matches:[{match:request.args.pattern}]};
 });
 assert.equal(result.error,undefined);
 assert.equal(result.result,"AID/");
});
test('PsychoScript local search, regex capture and binary replacement',()=>{
 const result=run(`
   const found = await api.Ripgrep.search({string:"a😀x12", pattern:"x(\\\\d+)", regex:true});
   const edited = await api.Ripgrep.replace({blob:new Uint8Array([1,2]), edits:[{start:1,end:2,replace:new Uint8Array([9])}]});
   return {found, bytes:Array.from(edited.value)};
 `);
 assert.equal(result.error,undefined); assert.equal(result.result.found.matches[0].start,3);
 assert.deepEqual(result.result.bytes,[1,9]);
});
