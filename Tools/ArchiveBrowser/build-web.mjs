import {stripTypeScriptTypes} from 'node:module';
import {readFileSync,writeFileSync} from 'node:fs';
const src=new URL('./Web/gallery.ts',import.meta.url);
writeFileSync(new URL('./Web/gallery.js',import.meta.url),stripTypeScriptTypes(readFileSync(src,'utf8'),{mode:'strip'}).replace(/[ \t]+$/gm,''));