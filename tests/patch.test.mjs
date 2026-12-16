import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import vm from 'node:vm';
import {test} from 'node:test';
import {brotliDecompressSync} from 'node:zlib';
const binary = brotliDecompressSync(await readFile(new URL('../src/MiniRP.Core/Vendor/binary.js.br', import.meta.url))).toString()
    + '\n' + await readFile(new URL('../src/MiniRP.Core/Storage/Binary.js', import.meta.url), 'utf8');
const source = await readFile(new URL('../src/MiniRP.Core/Patch.js', import.meta.url), 'utf8');
const {createRipgrep} = vm.runInThisContext(source + '\n({createRipgrep})');
const delegated=[];
test('a leading newline belongs to line one and paged matches retain their column', async () => {
  const string = "\n😀\n\nlast";
  const first = await ripgrep.search({string, pattern:"\n", after:1});
  assert.deepEqual(first.matches.map(m => [m.line, m.column]), [[1,1],[2,3],[3,1]]);
  const last = await ripgrep.search({string, pattern:"^|last", regex:true, offset:1, before:2});
  assert.deepEqual(last.matches[0].before, ["😀",""]);
  assert.equal(last.matches[0].line, 4);
});
const ripgrep = createRipgrep(async (method,args)=>{delegated.push({method,args});return {matches:[],total:0}});
test('context surrounds the entire match, including a terminating newline', async () => {
  for (const pattern of ["a\nb", "a\nb\n"]) {
    const [hit] = (await ripgrep.search({string:"\nhead\na\nb\nnext\n",pattern,before:3,after:3})).matches;
    assert.deepEqual(hit.before, ["", "head"]);
    assert.deepEqual(hit.after, ["next", ""]);
  }
});
test('search reports UTF-16 offsets, groups, context and pagination', async () => {
  const out=await ripgrep.search({string:'😀 x1\nx2',pattern:'x(\\d)',regex:true,before:1,limit:1});
  assert.equal(out.total,2); assert.equal(out.nextOffset,1);
  assert.deepEqual(out.matches[0],{start:3,end:5,line:1,column:4,match:'x1',groups:['1'],before:[],after:[]});
  const next=await ripgrep.search({string:'😀 x1\nx2',pattern:'x(\\d)',regex:true,before:1,offset:1});
  assert.deepEqual(next.matches[0].before,['😀 x1']);
  const files=await ripgrep.search({string:'x x',pattern:'x',mode:'files'});
  assert.deepEqual(files.files,[{count:2}]); assert.equal(files.fileCount,1);
  const literal=await ripgrep.search({string:'A+B a+b',pattern:'a+b',caseSensitive:false});
  assert.equal(literal.total,2);
});
test('replacement uses original ranges and validates the whole edit set', async () => {
  assert.equal((await ripgrep.replace({string:'a😀bc',edits:[{start:1,end:3,expect:'😀',replace:'X'},{start:4,end:5}]})).value,'aXb');
  assert.equal((await ripgrep.replace({string:'x2',edits:[{find:'x(\\d)',regex:true,replace:'[$1]'}]})).value,'[2]');
  assert.equal((await ripgrep.replace({string:'aa aa',edits:[{find:'aa',replace:'x',all:true}]})).changes,2);
  assert.deepEqual(await ripgrep.replace({string:'abc',edits:[{start:1,end:1,replace:'!'}],dryRun:true}),{changes:1});
  for (const edits of [[{find:'a'}],[{find:'missing'}],[{find:''}],[{start:-1,end:0}],
    [{start:0,end:2},{start:1,end:3}],[{start:1,end:1},{start:1,end:1}],[{start:0,end:1,expect:'z'}]])
    await assert.rejects(ripgrep.replace({string:'aaa',edits}));
});

test('literal case-insensitive edits count overlapping matches and validate options', async () => {
  assert.equal((await ripgrep.replace({string:'x Ab z',edits:[{find:'aB',caseSensitive:false,replace:'!'}]})).value,'x ! z');
  await assert.rejects(ripgrep.replace({string:'aAa',edits:[{find:'aa',caseSensitive:false,all:true,replace:'!'}]}));
  for (const edit of [{find:'x',regex:'yes'}, {find:'x',caseSensitive:0}, {start:0,end:1,all:true}, {start:0,end:1,caseSensitive:false}])
    await assert.rejects(ripgrep.replace({string:'x',edits:[edit]}));
});

test('end anchors and non-JavaScript group forms follow RegExp validation', async () => {
  const result = await ripgrep.search({string:'a\n', pattern:'$', regex:true});
  assert.equal(result.total, 1);
  assert.equal(result.matches[0].start, 2);
  for (const pattern of ['(?i)a', '(?>a)', "(?'name'a)", '(?#comment)a'])
    await assert.rejects(rgrep(pattern));
  async function rgrep(pattern) { return await ripgrep.search({string:'a', pattern, regex:true}); }
});

test('regex replacements handle missing captures and original prefix and suffix', async () => {
  for (const [text, pattern] of [['a', '(a|(b))\\2'], ['a', '(a|(?<b>b))\\k<b>']]) {
    const result = await ripgrep.search({string:text, pattern, regex:true});
    assert.equal(result.total, 1);
  }
  const result = await ripgrep.replace({string:'xabz', edits:[{
    find:'(?<one>a)(b)?', regex:true, replace:"[$01][$02][$03][$0][$`][$'][$<missing>]"
  }]});
  assert.equal(result.value, 'x[a][b][$03][$0][x][z][]z');
  const absent = await ripgrep.replace({string:'az', edits:[{find:'(a)', regex:true, replace:'$02'}]});
  assert.equal(absent.value, '$02z');
});

test('regex whitespace and case folding use non-Unicode JavaScript semantics', async () => {
  const result = await ripgrep.search({string:'a\u00a0\u0085\ufeffb', pattern:'\\s', regex:true});
  assert.deepEqual(result.matches.map(match => match.start), [1, 3]);
  assert.equal((await ripgrep.search({string:'KK', pattern:'k', regex:true, caseSensitive:false})).total, 1);
});
test('binary edits preserve container and MIME and use byte offsets', async () => {
  const original=new Uint8Array([0,255,2,255]);
  const out=await ripgrep.replace({blob:original,edits:[{find:new Uint8Array([255]),replace:new Uint8Array([8]),all:true}]});
  assert.equal(out.changes,2);
  assert.ok(out.value instanceof Uint8Array); assert.deepEqual([...out.value],[0,8,2,8]);
  assert.deepEqual([...original],[0,255,2,255]);
  const blob=await ripgrep.replace({blob:new Blob([original],{type:'application/x-fixture'}),edits:[{start:1,end:2,replace:new Uint8Array([4])}]});
  assert.equal(blob.value.type,'application/x-fixture');
  assert.deepEqual([...new Uint8Array(await blob.value.arrayBuffer())],[0,4,2,255]);
  const found=await ripgrep.search({blob:original,pattern:new Uint8Array([255]),offset:1});
  assert.equal(found.matches[0].start,3);
});
test('asset and path requests pass through to the host', async () => {
  await ripgrep.search({asset:'minirp://asset/fixture',pattern:'x',stores:['notes']});
  await ripgrep.replace({path:'workspace://fixture',edits:[],dryRun:true});
  assert.deepEqual(delegated.map(x=>x.method),['search','replace']);
  assert.deepEqual(delegated[0].args.stores,['notes']);
});
test('plugin invocation exposes Ripgrep', async () => {
  const bootstrap=await readFile(new URL('../src/MiniRP.Core/PluginBootstrap.js',import.meta.url),'utf8');
  const context=vm.createContext({ReadableStream,Blob,createStorageApi:()=>({storage:{},containerFS:{},library:{},assets:{}}),createFlows:()=>({stateFlow(){},sharedFlow(){}})});
  vm.runInContext(binary+'\n'+source+'\n'+bootstrap+`\nglobalThis.handlers={probe:async (_,api)=>await api.Ripgrep.replace({string:'abc',edits:[{start:1,end:2,replace:'X'}]})};`,context);
  context.payload=JSON.stringify({handler:'probe',event:{},hostSkills:{},environment:{},
    executionInfo:{uuid:'self',execution:'run'},callerInfo:{uuid:'caller',execution:'parent'}});
  vm.runInContext('__minirp.start("test",payload)',context);
  for(let i=0;i<20;i++){await new Promise(resolve=>setImmediate(resolve));const state=JSON.parse(vm.runInContext('__minirp.poll("test")',context));
    if(state.done){assert.equal(state.error,undefined);assert.deepEqual(state.result,{value:'aXc',changes:1});return}}
  assert.fail('Plugin did not finish');
});
test('binary codec preserves existing Library rows and writes byte-stable base64', async () => {
  const context=vm.createContext({ReadableStream});
  const result=await vm.runInContext(binary+`
    const Blob=createBinaryBlob(), codec=createBinaryCodec();
    (async () => {
      const old=codec.decode({$minirpBinary:"blob",type:"image/png",bytes:[0,128,255]});
      return JSON.stringify(await codec.encode([old,new Uint8Array([9,0,128,255]).subarray(1),await old.arrayBuffer()]));
    })()`,context);
  assert.deepEqual(JSON.parse(result),[
    {$minirpBinary:"blob",type:"image/png",base64:"AID/"},{$minirpBinary:"bytes",base64:"AID/"},{$minirpBinary:"buffer",base64:"AID/"}
  ]);
});

test('named and numbered captures preserve source order and JS replacement tokens', async () => {
  const found = await ripgrep.search({string:'ab', pattern:'(?<first>a)(b)', regex:true});
  assert.deepEqual(Array.from(found.matches[0].groups), ['a','b']);
  assert.equal(found.matches[0].namedGroups.first, 'a');
  assert.equal((await ripgrep.search({string:'aba',pattern:'(?<first>a)(b)\\1',regex:true})).total, 1);
  assert.equal((await ripgrep.search({string:'(',pattern:'('})).total, 1);
  assert.equal((await ripgrep.search({string:'a\rb\u2028',pattern:'.',regex:true})).total, 2);
  await assert.rejects(ripgrep.search({string:'a', pattern:'x'.repeat(1048577)}));
  const result = await ripgrep.replace({string:'ab', edits:[{find:'(?<first>a)(b)', regex:true, replace:'$1-$2-$<first>-$0-$$-$&-$12'}]});
  assert.equal(result.value, 'a-b-a-$0-$-ab-a2');
});
