import { readFileSync, readdirSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import assert from 'node:assert/strict';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const directory = join(root, 'HKA_Handball', 'Resources', 'Localization');
const languages = [
  'en', 'zh-Hans', 'hi', 'es', 'ar', 'fr', 'bn', 'pt', 'id', 'ur',
  'ru', 'de', 'ja', 'pcm', 'ar-EG', 'mr', 'vi', 'te',
  'sv', 'da', 'nb', 'hr', 'hu', 'sl', 'is', 'nl', 'ro', 'sr-Latn'
];

function readCatalog(code) {
  const text = readFileSync(join(directory, `${code}.json`), 'utf8').replace(/^\uFEFF/, '');
  const catalog = JSON.parse(text);
  assert(catalog && typeof catalog === 'object' && !Array.isArray(catalog), `${code}: expected an object`);
  // JSON.parse alone silently accepts duplicate keys.
  const keys = [...text.matchAll(/^\s*"((?:\\.|[^"\\])*)"\s*:/gm)].map(match => JSON.parse(`"${match[1]}"`));
  assert.equal(new Set(keys).size, keys.length, `${code}: duplicate keys`);
  return catalog;
}

function placeholders(value, context) {
  const unescaped = value.replaceAll('{{', '').replaceAll('}}', '');
  const tokens = [...unescaped.matchAll(/\{\d+(?:,-?\d+)?(?::[^{}]+)?\}/g)].map(match => match[0]).sort();
  assert(!/[{}]/.test(unescaped.replace(/\{\d+(?:,-?\d+)?(?::[^{}]+)?\}/g, '')),
    `${context}: malformed composite-format braces`);
  return tokens;
}

const inventory = readdirSync(directory).filter(name => name.endsWith('.json')).map(name => name.slice(0, -5));
assert.deepEqual(inventory.sort(), [...languages].sort(), 'Missing or unexpected language catalogs');
const english = readCatalog('en');
const keys = Object.keys(english).sort();
assert(keys.length > 100, 'English master unexpectedly empty or truncated');
let translatedValues = 0;
for (const code of languages) {
  const catalog = readCatalog(code);
  assert.deepEqual(Object.keys(catalog).sort(), keys, `${code}: key set differs from English`);
  const unchangedSentences = [];
  for (const key of keys) {
    const text = catalog[key];
    assert.equal(typeof text, 'string', `${code}/${key}: expected text`);
    assert(text.trim(), `${code}/${key}: empty translation`);
    assert(!text.includes('\uFFFD'), `${code}/${key}: Unicode replacement character`);
    assert.deepEqual(placeholders(text, `${code}/${key}`), placeholders(english[key], `en/${key}`),
      `${code}/${key}: placeholders differ`);
    if (code !== 'en' && text === english[key] &&
        (text.match(/\p{L}/gu)?.length ?? 0) >= 20 && !text.startsWith('HKA Handball')) {
      unchangedSentences.push(key);
    }
    if (code !== 'en' && text !== english[key]) translatedValues++;
  }
  assert(unchangedSentences.length < keys.length * 0.1,
    `${code}: too many unchanged English sentences (${unchangedSentences.join(', ')})`);
  if (unchangedSentences.length) {
    console.warn(`${code}: review unchanged long text: ${unchangedSentences.join(', ')}`);
  }
  console.log(`PASS ${code}: ${keys.length} nonempty keys, matching placeholders`);
}
console.log(`PASS ${languages.length} catalogs, ${keys.length * languages.length} values, ${translatedValues} non-English translations.`);
