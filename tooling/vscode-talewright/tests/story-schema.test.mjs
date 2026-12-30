import assert from 'node:assert/strict';
import { readFile, readdir } from 'node:fs/promises';
import { test } from 'node:test';
import Ajv from 'ajv';
import { parse } from 'yaml';

const root = new URL('../../../', import.meta.url);
const read = async path => readFile(new URL(path, root), 'utf8');
const schema = JSON.parse(await read('tooling/vscode-talewright/schemas/story.schema.json'));
const ajv = new Ajv({ allErrors: true, strict: false });
ajv.addSchema(schema);
const validateManifest = ajv.compile(schema);

function parsedYaml(source, name) {
  try {
    return parse(source, { uniqueKeys: true });
  } catch (error) {
    assert.fail(`${name} is not valid YAML: ${error.message}`);
  }
}

function assertValid(validator, value, name) {
  assert.equal(validator(value), true, `${name}: ${ajv.errorsText(validator.errors)}`);
}

function assertInvalid(validator, value, name, keyword) {
  assert.equal(validator(value), false, `${name} unexpectedly passed schema validation`);
  if (keyword) {
    assert.ok(validator.errors.some(error => error.keyword === keyword),
      `${name} should fail with ${keyword}: ${ajv.errorsText(validator.errors)}`);
  }
}

const compileSubschema = target => ajv.compile({
  $schema: schema.$schema,
  definitions: schema.definitions,
  ...target,
});

function markdownYaml(source, index) {
  const blocks = [...source.matchAll(/```yaml\r?\n([\s\S]*?)\r?\n```/g)];
  assert.ok(blocks[index], `missing documented YAML block ${index}`);
  return blocks[index][1];
}

test('schema validates the organization guide settings and trigger examples', async () => {
  const guide = await read('docs/guide/organizing-your-story.md');
  for (let index = 0; index < 7; index++) {
    const name = `organization guide YAML example ${index + 1}`;
    assertValid(validateManifest, parsedYaml(markdownYaml(guide, index), name), name);
  }
});

test('schema validates every shipped story configuration', async () => {
  for (const path of [
    'samples/LostRelic/story.talewright.yaml',
    'samples/LostRelic/dream/dream.talewright.yaml',
    'examples/CSharpStory/Story/Content/story.talewright.yaml',
  ]) {
    assertValid(validateManifest, parsedYaml(await read(path), path), path);
  }
});

test('theme stylesheet schema accepts ordered relative CSS paths and rejects unsafe entries', () => {
  const theme = compileSubschema(schema.definitions.theme);
  assertValid(theme, { stylesheets: [] }, 'empty stylesheet list');
  assertValid(theme, { stylesheets: ['styles/base.css', 'styles/dark.CSS'] }, 'ordered stylesheet paths');
  assertValid(theme, { stylesheets: ['styles/\u00A0base.css'] }, 'non-control character after the C1 range');
  for (const path of [
    '', 'styles/theme.scss', '../styles/base.css', '/styles/base.css', 'C:/styles/base.css',
    'https://example.test/theme.css', 'data:text/css,theme.css', 'styles\\base.css',
    'styles/base.css?version=1', 'styles/base.css#draft', 'styles//base.css', 'styles/\u0001base.css',
    'styles/\u007Fbase.css', 'styles/\u0085base.css', 'styles/\u009Fbase.css',
  ]) {
    assertInvalid(theme, { stylesheets: [path] }, `invalid stylesheet path ${JSON.stringify(path)}`);
  }
  assertInvalid(theme, { stylesheets: ['styles/base.css', 'styles/base.css'] }, 'duplicate stylesheet path');
  assertInvalid(theme, { styles: {} }, 'unimplemented theme key', 'additionalProperties');
});

test('script schema accepts ordered relative JS module paths and rejects unsafe entries', () => {
  const scriptPath = compileSubschema(schema.definitions.scriptPath);
  assertValid(validateManifest, { scripts: [] }, 'empty script list');
  assertValid(validateManifest, { scripts: ['scripts/ambient-audio.js', 'effects/passage-effects.JS'] },
    'ordered script paths');
  assertValid(scriptPath, 'scripts/worker.js', 'valid script path');
  for (const path of [
    '', 'scripts/worker.mjs', '../scripts/worker.js', '/scripts/worker.js', 'C:/scripts/worker.js',
    'https://example.test/worker.js', 'data:text/javascript,worker.js', 'scripts\\worker.js',
    'scripts/worker.js?version=1', 'scripts/worker.js#draft', 'scripts//worker.js',
    'scripts/\u0001worker.js', 'scripts/\u007Fworker.js', 'scripts/\u0085worker.js',
  ]) {
    assertInvalid(scriptPath, path, `invalid script path ${JSON.stringify(path)}`);
  }
  assertInvalid(validateManifest, { scripts: ['scripts/worker.js', 'scripts/worker.js'] },
    'duplicate script path', 'uniqueItems');
  assertInvalid(validateManifest, { scripts: 'scripts/worker.js' }, 'scripts must be a list');
});

test('schema accepts Talemark 2 and rejects retired and unsupported versions', () => {
  for (const value of ['0', '1', '1.0', '1e0', '+1', '0x01', '0o01', '3', '"2"', 'one']) {
    const name = `unsupported Talemark version ${value}`;
    const manifest = parsedYaml(`game:\n  id: language-version\n  title: Language version\n  start: beginning\n  talemark: ${value}\n`, name);
    assertInvalid(validateManifest, manifest, name);
  }

  const v2 = parsedYaml(`game:\n  id: decimal-vars\n  title: Decimal vars\n  start: beginning\n  talemark: 2\nvars:\n  short: .25\n  leading-zero: 0.25\n`, 'version 2 decimal variables');
  assertValid(validateManifest, v2, 'version 2 decimal variables');

  const v2Exponent = parsedYaml(`game:\n  id: exponent-vars\n  title: Exponent vars\n  start: beginning\n  talemark: 2\nvars:\n  hundred: 1e2\n`, 'version 2 exponent variable');
  assertValid(validateManifest, v2Exponent, 'version 2 exponent variable');

  const itemVars = parsedYaml(`game:\n  id: item-vars\n  title: Item vars\n  start: beginning\n  talemark: 2\nvars:\n  chosen: item:iron-ore\n  literal: "item:iron-ore"\n`, 'item and text variables');
  assertValid(validateManifest, itemVars, 'item and text variables');
  assert.equal(itemVars.vars.chosen, itemVars.vars.literal, 'schema receives normalized strings; compiler checks YAML quoting');

  delete v2.game.talemark;
  assertValid(validateManifest, v2, 'decimal variables without an explicit version');
});

test('player declarations may be in the root or a supporting configuration file', () => {
  const game = { id: 'root', title: 'Root', start: 'beginning' };
  assertValid(validateManifest, { game }, 'root with declarations in supporting files');
  assertValid(validateManifest, { game, characters: {} }, 'root with player in a supporting file');
  assertValid(validateManifest, {
    game, characters: { player: { 'first-name': 'Ada' } },
  }, 'root with player');
  assertValid(validateManifest, { characters: { guide: { 'first-name': 'Bea' } } }, 'character fragment');
  assertValid(validateManifest, { items: { coin: 'Coin' } }, 'item fragment');
});

test('inventory quantities are nonnegative and allow decimals', () => {
  const manifest = quantity => ({
    game: { id: 'inventory-quantity', title: 'Inventory quantity', start: 'beginning' },
    characters: { player: { 'first-name': 'Ada', inventory: { coin: quantity } } },
  });

  assertValid(validateManifest, manifest(0), 'zero inventory quantity');
  assertValid(validateManifest, manifest(3), 'positive inventory quantity');
  assertInvalid(validateManifest, manifest(-1), 'negative inventory quantity', 'minimum');
  assertValid(validateManifest, manifest(0.5), 'fractional inventory');
  assertInvalid(validateManifest, manifest(-0.5), 'negative fractional inventory', 'minimum');
});

test('inventory is not a valid item ID', () => {
  assertInvalid(validateManifest, { items: { inventory: 'Inventory' } }, 'reserved inventory item ID', 'not');
});

test('resource declarations and stat values allow decimals', () => {
  for (const [label, add] of [
    ['bounds', m => { m.game.ruleset = { stats: [{ id: 'mana', category: 'resource', min: 0.25 }] }; }],
    ['initial', m => { m.characters.player.stats = { mana: 12.5 }; }],
    ['modifiers', m => { m.items = { charm: { modifiers: { mana: 0.25 } } }; }],
    ['preset', m => { m.game.creation = { presets: { mage: { stats: { mana: 12.5 } } } }; }],
  ]) {
    const manifest = {
      game: { id: 'resource', title: 'Resource', start: 'beginning' },
      characters: { player: { 'first-name': 'Ada' } },
    };
    add(manifest);
    assertValid(validateManifest, manifest, `fractional ${label}`);
  }
});

test('item grammar has explicit enum/boolean values and independent defaults', () => {
  const item = compileSubschema(schema.definitions.itemValue);
  for (const value of ['sword', {}, { name: 'armor', uncountable: true, divisible: true },
    { name: 'armor', uncountable: 'true' }, { name: 'armor', uncountable: 'false' },
    { stowable: false }, { stowable: 'true' }, { stowable: 'false' },
    { name: 'pants', 'name-agreement': 'plural' },
    { name: 'pair of boots', 'name-agreement': 'singular', uncountable: false,
      rarity: 'rare', weight: 2, cursed: false }]) {
    assertValid(item, value, JSON.stringify(value));
  }
  for (const value of [{ 'name-agreement': 'many' }, { 'name-agreement': true },
    { 'name-agreement': ['singular'] }, { uncountable: 'sometimes' },
    { uncountable: 'yes' }, { uncountable: 'no' }, { uncountable: 1 }, { uncountable: {} },
    { divisible: 'yes' }, { divisible: 1 }, { stowable: 'maybe' }, { stowable: 1 }, { stowable: null }]) {
    assertInvalid(item, value, JSON.stringify(value));
  }
  for (const invalidProperty of [null, '', [], {}]) {
    assertInvalid(item, { rarity: invalidProperty }, `custom item property ${JSON.stringify(invalidProperty)}`);
  }
  assertInvalid(item, { 'invalid key': 'unexpected' }, 'invalid custom item key', 'propertyNames');
  assertInvalid(item, { count: 5 }, 'reserved held count key', 'propertyNames');
  assertValid(item, { Count: 5, counter: 7 }, 'other custom item keys');
  assert.deepEqual(schema.definitions.item.additionalProperties, { $ref: '#/definitions/itemPropertyValue' });
  assert.equal(schema.definitions.item.properties['name-agreement'].default, 'singular');
  assert.equal(schema.definitions.item.properties.uncountable.default, false);
});

test('custom item numeric properties allow decimals', () => {
  const manifest = {
    game: { id: 'item-properties', title: 'Item properties', start: 'beginning' },
    items: { charm: { weight: 1.5 } },
  };
  assertValid(validateManifest, manifest, 'fractional item property');
});

test('compiler and schema accept the same identifiers', async () => {
  const pattern = schema.definitions.identifier.pattern;
  assert.ok(pattern.startsWith('^') && pattern.endsWith('$'), 'schema identifier pattern must be anchored');

  // EditorManifestSchemaTests and grammar.test.mjs use the same fixture and faction-key position.
  const fixture = JSON.parse(await read('tooling/vscode-talewright/tests/fixtures/identifiers.json'));
  const manifest = id => ({
    game: {
      id: 'identifier-test',
      title: 'Identifier test',
      start: 'beginning',
    },
    characters: { player: { 'first-name': 'Ada' } },
    factions: { [id]: { name: 'Test' } },
  });
  for (const id of fixture.valid) {
    assertValid(validateManifest, manifest(id), `identifier ${JSON.stringify(id)}`);
  }

  for (const id of fixture.invalid) {
    assertInvalid(validateManifest, manifest(id), `invalid identifier ${JSON.stringify(id)}`, 'pattern');
  }

  const creationStats = compileSubschema(schema.definitions.creation.properties.stats);
  assertValid(creationStats, { str: [8] }, 'creation stat ID');
  assertInvalid(creationStats, { 'bad/id': [8] }, 'invalid creation stat ID', 'propertyNames');
});

// Docs whose yaml blocks are all manifest examples. Keep in sync with the documentedManifests Nx input.
const documentedManifestDocs = [
  'docs/reference/talemark-syntax.md',
  'docs/guide/first-story.md',
  'docs/guide/authoring-recipes.md',
  'docs/guide/organizing-your-story.md',
  'docs/guide/debugger-test-plan.md',
  'docs/guide/writing-stories.md',
  'docs/guide/cheat-sheet.md',
];

async function documentedYaml() {
  const examples = [];
  for (const path of documentedManifestDocs) {
    const blocks = [...(await read(path)).matchAll(/```yaml\r?\n([\s\S]*?)\r?\n```/g)];
    assert.ok(blocks.length > 0, `${path} has no documented YAML examples`);
    blocks.forEach((block, index) => examples.push({ name: `${path} YAML example ${index + 1}`, source: block[1] }));
  }
  return examples;
}

// Every yaml block in those docs is a manifest example: complete when it declares game.id, otherwise a
// fragment shown in context, which must still validate once placed in a minimal story.
test('schema validates complete and contextual documented manifest examples', async () => {
  const examples = await documentedYaml();
  for (const { name, source } of examples) {
    const example = parsedYaml(source, name);
    assert.ok(example && typeof example === 'object' && !Array.isArray(example) && Object.keys(example).length > 0,
      `${name} must be a non-empty manifest mapping`);
    if (example.game?.id !== undefined) {
      assertValid(validateManifest, example, name);
      continue;
    }
    const { pronouns, ...fragment } = example;
    const story = {
      characters: { player: { 'first-name': 'Ada', ...(pronouns === undefined ? {} : { pronouns }) } },
      ...fragment,
      game: {
        id: 'documented-fragment',
        title: 'Documented fragment',
        start: 'beginning',
        ...fragment.game,
      },
    };
    assertValid(validateManifest, story, name);
  }

  const writingGuide = await read('docs/guide/writing-stories.md');
  for (const [property, snippet] of [
    ['flags', '[alarm-raised]'],
    ['flags', '{ alarm-raised: false, guide-trusts-you: true }'],
    ['vars', '{ bribes: 0 }'],
  ]) {
    const value = parsedYaml(`${property}: ${snippet}`, `documented ${property} shorthand`)[property];
    assertValid(validateManifest, {
      game: {
        id: 'documented-shorthand',
        title: 'Documented shorthand',
        start: 'beginning',
      },
      characters: { player: { 'first-name': 'Ada' } },
      [property]: value,
    }, `documented ${property} shorthand`);
  }
  assert.ok(writingGuide.includes('`flags: [alarm-raised]`'));
  assert.ok(writingGuide.includes('`flags: { alarm-raised: false, guide-trusts-you: true }`'));
  assert.ok(writingGuide.includes('`vars: { bribes: 0 }`'));
});

test('custom possessive pronouns require nested determiner and independent values', () => {
  const validate = compileSubschema(schema.definitions.customPronouns);
  const pronouns = {
    subject: 'xe',
    object: 'xem',
    'possessive-pronoun': { determiner: 'xer', independent: 'xers' },
    reflexive: 'xemself',
    agreement: 'singular',
  };
  assertValid(validate, pronouns, 'nested possessive forms');
  for (const forms of ['xers', null, [], {}, { determiner: 'xer' }, { independent: 'xers' },
    { determiner: '', independent: 'xers' }, { determiner: 'xer', independent: [] }]) {
    assertInvalid(validate, { ...pronouns, 'possessive-pronoun': forms }, `invalid forms ${JSON.stringify(forms)}`);
  }
  const { 'possessive-pronoun': omitted, ...missing } = pronouns;
  assertInvalid(validate, missing, 'missing possessive forms', 'required');
  assertInvalid(validate, { ...pronouns, possessive: 'xer' }, 'old flat possessive', 'additionalProperties');
});

test('pronoun and displayed-name agreement are independent, explicit grammar fields', () => {
  const validatePronouns = compileSubschema(schema.definitions.customPronouns);
  const validateCharacter = compileSubschema(schema.definitions.character);
  const pronouns = {
    subject: 'xe', object: 'xem', reflexive: 'xemself',
    'possessive-pronoun': { determiner: 'xyr', independent: 'xyrs' },
    agreement: 'singular',
  };
  const { agreement, ...missing } = pronouns;
  assertInvalid(validatePronouns, missing, 'missing agreement', 'required');
  for (const value of [true, false, 'yes', 'Singular', null, [], {}, '']) {
    assertInvalid(validatePronouns, { ...pronouns, agreement: value }, 'invalid agreement');
    assertInvalid(validateCharacter, { 'first-name': 'Ada', 'name-agreement': value }, 'invalid name agreement');
  }
  for (const agreement of ['singular', 'plural']) {
    for (const nameAgreement of ['singular', 'plural']) {
      assertValid(validateCharacter, {
        'first-name': 'the pack', 'name-agreement': nameAgreement, pronouns: { ...pronouns, agreement },
      }, 'independent grammatical fields');
    }
  }
  for (const replacement of [false, true]) {
    assertInvalid(validatePronouns, { ...(replacement ? pronouns : missing), plural: false },
      'obsolete pronoun plural', 'additionalProperties');
    assertInvalid(validateCharacter, {
      'first-name': 'the goblins', plural: true, ...(replacement ? { 'name-agreement': 'plural' } : {}),
    }, 'obsolete character plural', 'additionalProperties');
  }
});

test('schema rejects unknown keys at every closed reader mapping', async () => {
  const directory = 'engine/src/Talewright.Talemark/Parsing/';
  const readerFiles = (await readdir(new URL(directory, root)))
    .filter(file => file.startsWith('StoryYaml') && file.endsWith('.cs'));
  const source = (await Promise.all(readerFiles.map(file => read(`${directory}${file}`)))).join('\n');

  // Readers name keys through Talemark vocabulary constants, which may alias other vocabulary constants.
  const vocabularyDirectory = 'engine/src/Talewright.Talemark/Vocabulary/';
  const constants = new Map();
  const vocabularyFiles = (await readdir(new URL(vocabularyDirectory, root)))
    .filter(file => file.endsWith('.cs'))
    .map(file => `${vocabularyDirectory}${file}`);
  vocabularyFiles.push('engine/src/Talewright.Rules/Effects/ItemPropertyNames.cs');
  for (const path of vocabularyFiles) {
    const file = path.slice(path.lastIndexOf('/') + 1);
    const type = file.slice(0, -'.cs'.length);
    const text = await read(path);
    for (const [, name, value] of text.matchAll(/const string (\w+) = ([^;]+);/g)) {
      constants.set(`${type}.${name}`, { type, value: value.trim() });
    }
  }
  const resolve = (reference, seen = new Set()) => {
    const literal = /^"([^"]+)"$/.exec(reference);
    if (literal) return literal[1];
    assert.ok(!seen.has(reference), `vocabulary constant ${reference} is circular`);
    seen.add(reference);
    const constant = constants.get(reference);
    assert.ok(constant, `vocabulary constant ${reference} should be discoverable`);
    const target = constant.value.includes('.') ? constant.value : `${constant.type}.${constant.value}`;
    return /^"/.test(constant.value) ? resolve(constant.value, seen) : resolve(target, seen);
  };

  const keyPattern = String.raw`(?:"[^"]+"|ManifestVocabulary\.\w+)`;
  const readerSets = [...source.matchAll(new RegExp(String.raw`CheckKeys\(\w+,\s*((?:${keyPattern}\s*,?\s*)+)\);`, 'g'))]
    .map(match => [...match[1].matchAll(new RegExp(keyPattern, 'g'))].map(key => resolve(key[0])).sort());
  assert.ok(readerSets.length > 0, 'reader CheckKeys lists should be discoverable');
  assert.equal(readerSets.length, [...source.matchAll(/\.CheckKeys\(/g)].length,
    'every reader CheckKeys call should be discoverable');

  const closed = [
    ['root', schema, { game: { id: 'test', title: 'Test', start: 'beginning' }, characters: { player: { 'first-name': 'Ada' } } }],
    ['theme', schema.definitions.theme, { stylesheets: [] }],
    ['game', schema.properties.game, { id: 'test', title: 'Test', start: 'beginning' }],
    ['ruleset', schema.definitions.ruleset, {}],
    ['characterSheet', schema.definitions.characterSheet, {}],
    ['statDefinition', schema.definitions.statDefinition, { id: 'courage' }],
    ['character', schema.definitions.character, { 'first-name': 'Ada' }],
    ['customPronouns', schema.definitions.customPronouns, {
      subject: 'xe',
      object: 'xem',
      'possessive-pronoun': { determiner: 'xyr', independent: 'xyrs' },
      reflexive: 'xemself',
      agreement: 'singular',
    }],
    ['possessivePronouns', schema.definitions.possessivePronouns, { determiner: 'xyr', independent: 'xyrs' }],
    ['faction', schema.definitions.faction, {}],
    ['creation', schema.definitions.creation, {}],
    ['preset', schema.definitions.preset, {}],
    ['trigger', schema.definitions.trigger, { id: 't', when: 'true', do: 'set flag:ready' }],
    ['triggerAction', schema.definitions.triggerAction, { divert: 'next' }],
  ];

  const schemaSets = closed.map(([name, target]) => {
    assert.equal(target.additionalProperties, false, `${name} must close its key set`);
    const keys = Object.keys(target.properties ?? {}).sort();
    assert.ok(readerSets.some(readerKeys => JSON.stringify(readerKeys) === JSON.stringify(keys)),
      `${name} keys should match one of StoryYamlReader.CheckKeys lists`);

    const invalid = structuredClone(closed.find(entry => entry[0] === name)[2]);
    invalid.__unknown_editor_schema_test__ = 'unexpected';
    const validate = name === 'root' ? validateManifest : compileSubschema(target);
    assertInvalid(validate, invalid, `${name} unknown key`, 'additionalProperties');
    return keys;
  });

  for (const readerKeys of readerSets) {
    assert.ok(schemaSets.some(keys => JSON.stringify(keys) === JSON.stringify(readerKeys)),
      `reader key list [${readerKeys.join(', ')}] must have a closed schema mapping`);
  }
});

test('shared compiler/schema manifest fixtures cover supported forms and diagnostic differences', async () => {
  const directory = 'tooling/vscode-talewright/tests/fixtures/manifests/';
  const cases = JSON.parse(await read(`${directory}cases.json`));
  assert.deepEqual(cases.map(fixture => fixture.file).sort(),
    (await readdir(new URL(directory, root))).filter(file => file.endsWith('.yaml')).sort());
  for (const fixture of cases) {
    const manifest = parsedYaml(await read(`${directory}${fixture.file}`), fixture.file);
    if (fixture.schemaValid) {
      assertValid(validateManifest, manifest, fixture.file);
    } else {
      assertInvalid(validateManifest, manifest, fixture.file);
    }
  }
});

test('schema rejects null for each optional manifest container', () => {
  const base = {
    game: { id: 'null-containers', title: 'Null containers', start: 'beginning' },
    characters: { player: { 'first-name': 'Ada' } },
  };
  assertValid(validateManifest, base, 'base manifest');
  const paths = [
    ['game', 'ruleset'], ['game', 'ruleset', 'disable'], ['game', 'ruleset', 'stats'],
    ['game', 'creation'], ['game', 'creation', 'pronouns'], ['game', 'creation', 'stats'],
    ['game', 'creation', 'stats', 'str'], ['game', 'creation', 'presets'],
    ['game', 'creation', 'presets', 'explorer'], ['game', 'creation', 'presets', 'explorer', 'stats'],
    ['characters'], ['characters', 'player'], ['characters', 'player', 'stats'],
    ['characters', 'player', 'inventory'], ['items'], ['items', 'coin', 'modifiers'],
    ['factions'], ['flags'], ['vars'], ['triggers'], ['scripts'],
  ];
  for (const path of paths) {
    const manifest = structuredClone(base);
    let parent = manifest;
    for (const key of path.slice(0, -1)) parent = parent[key] ??= {};
    parent[path.at(-1)] = null;
    assertInvalid(validateManifest, manifest, path.join('.'));
    assert.ok(validateManifest.errors.some(error => error.instancePath === `/${path.join('/')}`),
      `${path.join('.')} should be rejected at its own location: ${ajv.errorsText(validateManifest.errors)}`);
  }
});

test('schema permits custom ruleset IDs without hard-coding registrations', async () => {
  const story = parsedYaml(await read(
    'tooling/vscode-talewright/tests/fixtures/manifests/supported-forms.yaml'), 'supported forms');
  story.game.ruleset = { base: 'project-rules' };
  assertValid(validateManifest, story, 'custom ruleset ID');
});

test('governing-attribute is an optional identifier restricted to explicit skill definitions', () => {
  const validate = compileSubschema(schema.definitions.statDefinition);
  assertValid(validate, { id: 'tracking', category: 'skill', 'governing-attribute': 'grit' }, 'custom attribute link');
  assertValid(validate, { id: 'athletics', category: 'skill', 'governing-attribute': 'str' }, 'built-in skill override');
  assertValid(validate, { id: 'tracking', category: 'skill' }, 'unlinked skill');
  for (const link of [{ governingAttribute: 'str' }, { governingAttribute: 'str', 'governing-attribute': 'grit' }]) {
    assertInvalid(validate, { id: 'tracking', category: 'skill', ...link }, 'camelCase key', 'additionalProperties');
  }
  for (const category of ['attribute', 'resource', 'progression', 'custom', undefined]) {
    assertInvalid(validate, {
      id: 'tracking', ...(category === undefined ? {} : { category }), 'governing-attribute': 'grit',
    }, `invalid link category ${category}`);
  }
  for (const target of ['', 'bad/id', null, [], {}, 3]) {
    assertInvalid(validate, { id: 'tracking', category: 'skill', 'governing-attribute': target }, 'invalid attribute ID');
  }
});

test('preset IDs use the shared identifier rule and retain the existing 80-character bound', () => {
  const validate = compileSubschema(schema.definitions.creation.properties.presets);
  for (const id of ['', ' space ', 'bad/id', 'x'.repeat(81)]) {
    assertInvalid(validate, { [id]: {} }, `invalid preset ID ${JSON.stringify(id)}`, 'propertyNames');
  }
  for (const id of ['x', 'x'.repeat(80), 'custom-preset']) {
    assertValid(validate, { [id]: {} }, `valid preset ID ${JSON.stringify(id)}`);
  }
});

test('trigger do accepts scalar effects and effect/divert mappings', () => {
  const validate = compileSubschema(schema.definitions.trigger);
  const trigger = { id: 'ending', when: 'true' };
  for (const action of [
    'set flag:ready',
    { effect: 'set flag:ready' },
    { divert: 'death-ending' },
    { divert: 'END', effect: 'player:hp += 10' },
  ]) {
    assertValid(validate, { ...trigger, do: action }, `trigger do ${JSON.stringify(action)}`);
  }
  for (const action of [{}, { effect: '' }, { divert: '' }, { effect: 'set flag:ready', target: 'END' }]) {
    assertInvalid(validate, { ...trigger, do: action }, `invalid trigger do ${JSON.stringify(action)}`);
  }
});

test('schema rejects missing required fields, wrong types, and invalid closed enums', () => {
  assertValid(validateManifest, {
    characters: { guide: { 'first-name': 'Wick' } },
  }, 'individual fragment without game or player');
  assertInvalid(validateManifest, { game: { id: 'missing-fields' } }, 'missing game fields', 'required');
  assertInvalid(validateManifest, {
    id: 'old-format',
    title: 'Old format',
    start: 'beginning',
  }, 'old top-level game settings', 'additionalProperties');
  assertInvalid(validateManifest, {
    game: {
      id: 'wrong-types',
      title: 'Wrong types',
      start: 'beginning',
      randomness: 'always',
    },
    characters: { player: { 'first-name': 'Ada', inventory: 12 } },
  }, 'wrong types and randomness enum');
  assertInvalid(validateManifest, {
    game: {
      id: 'wrong-trigger',
      title: 'Wrong trigger',
      start: 'beginning',
    },
    characters: { player: { 'first-name': 'Ada' } },
    triggers: [{ id: 'bad', when: 'true', do: 'set flag:ready', once: 'sometimes' }],
  }, 'wrong trigger scalar');
  assertInvalid(validateManifest, {
    game: {
      id: 'wrong-creation',
      title: 'Wrong creation',
      start: 'beginning',
      creation: { pronouns: ['they', 'they'], stats: { str: [] } },
    },
    characters: { player: { 'first-name': 'Ada' } },
  }, 'creation value constraints');
});

test('schema sees YAML 2.0 as numeric version 2; the compiler checks the spelling', () => {
  const manifest = parsedYaml(`
game:
  id: talemark-decimal
  title: Talemark decimal
  start: beginning
  talemark: 2.0
characters:
  player:
    first-name: Ada
`, 'Talemark decimal manifest');

  assertValid(validateManifest, manifest, 'Talemark decimal manifest');
});
