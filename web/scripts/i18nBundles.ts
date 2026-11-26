// Splits the UI translations into a small core and per-feature groups, so a page loads only the strings it uses.
//
// The source of truth stays one JSON file per language (src/i18n/{bg,en,fi}.json: lint checks key parity there). Which
// top-level keys form a group is in src/i18n/groups.json; every other key is "core" (the shell, navigation, shared UI).
// `coreExtra` lists dotted paths inside a group that always-loaded code uses: they are moved into the core.
//
// Virtual modules:
//   src/i18n/{lang}.json?raw&i18n={group}  the JSON text of one group in one language (`core` for the rest). Without this plugin (the
//                                     Cypress component dev server) the query is ignored and the whole file loads: still correct.
//   virtual:i18n/group/{group}        side-effect module: starts loading the group when a chunk that uses it is evaluated. The route
//                                     (src/app/withStrings.ts) and the lazy components wait for `stringsReady()` before they render.
//                                     (Not a top-level await: that makes the bundler split the shared chunks into many small files.)
//
// The transform adds `import 'virtual:i18n/group/{group}'` to every source file that mentions a key of that group
// (`t('admin.users.title')`, a `'admin.nav.x'` constant...). Nobody has to remember it; `scripts/check-i18n.mjs` fails when an
// always-loaded file (the shell, src/ui, src/lib...) mentions a group key, because that would put the group on every page.
import { readFileSync } from 'node:fs';
import { resolve, sep } from 'node:path';
import type { Plugin, ViteDevServer } from 'vite';
import { LANGUAGES } from '../src/i18n/languages.ts';

/** `…/src/i18n/en.json?raw&i18n=admin` (`?import&raw&i18n=admin` in the dev server) */
const DATA_ID = new RegExp(`[\\\\/]src[\\\\/]i18n[\\\\/](${LANGUAGES.join('|')})\\.json\\?(?:[^#]*&)?raw&(?:[^#]*&)?i18n=(\\w+)$`);
const GROUP = 'virtual:i18n/group/';
const RESOLVED = '\0';

type Groups = Record<string, string[]>;
type Tree = Record<string, unknown>;

/** src/i18n/groups.json: the lazy groups (top-level keys), and dotted paths inside them that always-loaded code uses (they stay in core). */
export interface GroupConfig {
  groups: Groups;
  coreExtra: string[];
}

export function readGroups(root: string): GroupConfig {
  const config = JSON.parse(readFileSync(resolve(root, 'src', 'i18n', 'groups.json'), 'utf8')) as Partial<GroupConfig>;
  return { groups: config.groups ?? {}, coreExtra: config.coreExtra ?? [] };
}

function isTree(value: unknown): value is Tree {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

/** Copies the value at a dotted path of `from` into `into` (creating the objects on the way). */
function pick(from: Tree, path: string[], into: Tree): void {
  const [head, ...rest] = path;
  if (head === undefined || !(head in from)) return;
  if (rest.length === 0) {
    into[head] = from[head];
    return;
  }
  const source = from[head];
  if (!isTree(source)) return;
  let target = into[head];
  if (!isTree(target)) {
    target = {};
    into[head] = target;
  }
  pick(source, rest, target as Tree);
}

/** A copy of `tree` without the dotted paths; objects left empty are dropped. */
function omit(tree: Tree, paths: string[][]): Tree {
  const out: Tree = {};
  for (const [key, value] of Object.entries(tree)) {
    const here = paths.filter((path) => path[0] === key);
    if (here.some((path) => path.length === 1)) continue;
    if (here.length > 0 && isTree(value)) {
      const inner = omit(value, here.map((path) => path.slice(1)));
      if (Object.keys(inner).length > 0) out[key] = inner;
    } else {
      out[key] = value;
    }
  }
  return out;
}

/** True when a key literal is one that always-loaded code may use (it is, or is under, a core path). */
export function isCoreLiteral(literal: string, coreExtra: string[]): boolean {
  // `fridge.merged` is the plural base of the keys `fridge.merged_one` and `fridge.merged_other`.
  return coreExtra.some((path) => literal === path || literal.startsWith(`${path}.`) || path.startsWith(`${literal}_`));
}

/** The group of each top-level key, e.g. admin -> 'admin', about -> 'info'. */
export function groupOfKey(groups: Groups): Map<string, string> {
  const map = new Map<string, string>();
  for (const [group, keys] of Object.entries(groups)) for (const key of keys) map.set(key, group);
  return map;
}

/** Matches a quoted key literal of a group: 'admin.users.title', "admin.x", `admin.${x}` (group 1: the dotted literal, group 2: the top-level key). */
export function groupKeyPattern(groups: Groups): RegExp {
  const keys = Object.values(groups).flat();
  return new RegExp(`['"\`](\\b(${keys.join('|')})\\.[\\w.]*)`, 'g');
}

/** The groups a piece of code needs: those with a key literal that is not a core path. */
export function groupsMentioned(code: string, { groups, coreExtra }: GroupConfig): string[] {
  const owner = groupOfKey(groups);
  const found = new Set<string>();
  for (const match of code.matchAll(groupKeyPattern(groups))) {
    if (isCoreLiteral(match[1] ?? '', coreExtra)) continue;
    const group = owner.get(match[2] ?? '');
    if (group !== undefined) found.add(group);
  }
  return [...found].sort();
}

export function i18nBundles(): Plugin {
  let root = process.cwd();
  let config: GroupConfig = { groups: {}, coreExtra: [] };
  const bundles = new Map<string, Tree>();
  let isClientBuild = false;

  const read = (lang: string): Tree => {
    let bundle = bundles.get(lang);
    if (!bundle) {
      bundle = JSON.parse(readFileSync(resolve(root, 'src', 'i18n', `${lang}.json`), 'utf8')) as Tree;
      bundles.set(lang, bundle);
    }
    return bundle;
  };
  const slice = (lang: string, group: string): Tree => {
    const full = read(lang);
    const { groups, coreExtra } = config;
    const paths = coreExtra.map((path) => path.split('.'));
    if (group === 'core') {
      const grouped = new Set(Object.values(groups).flat());
      const core = Object.fromEntries(Object.entries(full).filter(([key]) => !grouped.has(key)));
      for (const path of paths) pick(full, path, core);
      return core;
    }
    const own = Object.fromEntries((groups[group] ?? []).filter((key) => key in full).map((key) => [key, full[key]]));
    return omit(own, paths);
  };
  const srcDir = (): string => resolve(root, 'src') + sep;
  const i18nDir = (): string => resolve(root, 'src', 'i18n') + sep;

  return {
    name: 'fridgefork-i18n-bundles',
    enforce: 'pre',
    configResolved(resolved) {
      root = resolved.root;
      config = readGroups(root);
      isClientBuild = resolved.command === 'build' && !resolved.build.ssr;
    },
    buildStart() {
      bundles.clear();
    },
    configureServer(server: ViteDevServer) {
      const reload = (file: string): void => {
        if (!resolve(file).startsWith(i18nDir()) || !file.endsWith('.json')) return;
        bundles.clear();
        config = readGroups(root);
        for (const module of server.moduleGraph.idToModuleMap.values()) {
          if (module.id !== null && DATA_ID.test(module.id)) server.moduleGraph.invalidateModule(module);
        }
        server.ws.send({ type: 'full-reload' });
      };
      server.watcher.on('change', reload);
    },
    resolveId(id) {
      if (id.startsWith(GROUP)) return `${RESOLVED}${id}`;
      return null;
    },
    load(id) {
      const data = DATA_ID.exec(id);
      if (data) {
        const [, lang = '', group = ''] = data;
        if (group !== 'core' && !(group in config.groups)) this.error(`Unknown i18n group "${group}" (src/i18n/groups.json)`);
        this.addWatchFile(resolve(root, 'src', 'i18n', `${lang}.json`));
        // The text of the JSON, as the loaders in src/i18n/i18n.ts ask for it with ?raw.
        return `export default ${JSON.stringify(JSON.stringify(slice(lang, group)))};`;
      }
      if (!id.startsWith(RESOLVED)) return null;
      const name = id.slice(RESOLVED.length);
      if (name.startsWith(GROUP)) {
        const group = name.slice(GROUP.length);
        if (!(group in config.groups)) this.error(`Unknown i18n group "${group}"`);
        const runtime = resolve(root, 'src', 'i18n', 'i18n.ts').split(sep).join('/');
        return `import { ensureGroup } from ${JSON.stringify(runtime)};\nensureGroup(${JSON.stringify(group)});`;
      }
      return null;
    },
    /**
     * Writes which groups each output chunk uses (dist/.vite/i18n-groups.json), for the prerender and the edge Functions: they
     * preload the strings of a page next to its chunks. Only the browser build has it.
     */
    generateBundle(_options, bundle) {
      if (!isClientBuild) return;
      const used: Record<string, string[]> = {};
      for (const chunk of Object.values(bundle)) {
        if (chunk.type !== 'chunk') continue;
        const groups = chunk.moduleIds.filter((id) => id.startsWith(`${RESOLVED}${GROUP}`)).map((id) => id.slice(RESOLVED.length + GROUP.length));
        if (groups.length > 0) used[chunk.fileName] = [...new Set(groups)].sort();
      }
      this.emitFile({ type: 'asset', fileName: '.vite/i18n-groups.json', source: JSON.stringify(used, null, 1) });
    },
    transform(code, id) {
      const file = id.split('?')[0] ?? id;
      if (!/\.(?:tsx?|jsx?)$/.test(file) || file.includes('\0')) return null;
      const path = resolve(file);
      if (!path.startsWith(srcDir()) || path.startsWith(i18nDir()) || path.includes(`${sep}generated${sep}`)) return null;
      const mentioned = groupsMentioned(code, config);
      if (mentioned.length === 0) return null;
      // On the first line, so the line numbers of the code (and its source map) do not move.
      return { code: `${mentioned.map((group) => `import ${JSON.stringify(`${GROUP}${group}`)};`).join('')}${code}`, map: null };
    },
  };
}
