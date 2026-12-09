import fs from 'node:fs';
const m = new WebAssembly.Module(fs.readFileSync(new URL('eh.wasm', import.meta.url)));
const i = new WebAssembly.Instance(m, { env: { block: new WebAssembly.Suspending(() => new Promise(r => setTimeout(r, 5))) } }).exports;
console.log('JSPI: caught after resume ->', await WebAssembly.promising(i.jspi_eh)());
console.log('wasmfx: propagated to resumer ->', i.fx_eh());
