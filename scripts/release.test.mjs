// Tests for scripts/release.mjs: node --test scripts/release.test.mjs
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { execFileSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { addVersions, main, readBuilds, readNotes, setVersion, versionFromTag, zipName } from './release.mjs';

const notes = '### Fixed\n- Something.\n';

const builds = [
    { id: 'jf10.11', targetAbi: '10.11.9.0' },
    { id: 'jf12', targetAbi: '12.0.0.0' },
];

function manifest() {
    return [{ guid: 'g', name: 'Rate & Recommend', versions: [] }];
}

function checksums(version) {
    return {
        [zipName(version, 'jf10.11')]: 'a'.repeat(32),
        [zipName(version, 'jf12')]: 'b'.repeat(32),
    };
}

test('a tag vX.Y.Z gives plugin version X.Y.Z.0', () => {
    assert.deepEqual(versionFromTag('v1.2.3'), { semver: '1.2.3', plugin: '1.2.3.0' });
    assert.throws(() => versionFromTag('1.2.3'));
    assert.throws(() => versionFromTag('v1.2'));
});

test('release notes are the generated file, trimmed, and must not be empty', () => {
    assert.equal(readNotes('\r\n### Fixed\r\n- Something.\r\n\r\n'), '### Fixed\n- Something.');
    assert.throws(() => readNotes('  \n'), /empty/);
    assert.throws(() => readNotes(undefined), /empty/);
});

test('the released version is written into build.yaml without touching anything else', () => {
    const yaml = 'name: "X"\nversion: "1.0.3.0"\nbuilds:\n  - id: "jf12"\n    targetAbi: "12.0.0.0"\n';
    assert.equal(setVersion(yaml, '1.1.0.0'), yaml.replace('1.0.3.0', '1.1.0.0'));
    assert.throws(() => setVersion('name: "X"\n', '1.1.0.0'), /no version line/);
});

test('builds and target ABIs come from build.yaml', () => {
    assert.deepEqual(readBuilds(readFileSync(new URL('../build.yaml', import.meta.url), 'utf8')), [{ id: 'jf12', targetAbi: '12.0.0.0' }]);
});

test('new versions go on top, Jellyfin 12 first, old versions are kept', () => {
    const m = manifest();
    addVersions(m, { tag: 'v1.0.0', repo: 'o/r', timestamp: 't1', changelog: 'c1', builds, checksums: checksums('1.0.0.0') });
    addVersions(m, { tag: 'v1.0.1', repo: 'o/r', timestamp: 't2', changelog: 'c2', builds, checksums: checksums('1.0.1.0') });

    assert.deepEqual(m[0].versions.map((v) => `${v.version} ${v.targetAbi}`), [
        '1.0.1.0 12.0.0.0',
        '1.0.1.0 10.11.9.0',
        '1.0.0.0 12.0.0.0',
        '1.0.0.0 10.11.9.0',
    ]);
    const first = m[0].versions[0];
    assert.equal(first.sourceUrl, 'https://github.com/o/r/releases/download/v1.0.1/ratings-recommendations_1.0.1.0_jf12.zip');
    assert.equal(first.checksum, 'b'.repeat(32));
    assert.equal(first.changelog, 'c2');
    assert.equal(first.timestamp, 't2');
});

test('only the lowest build may target a minor version', () => {
    const risky = [{ id: 'jf10.11', targetAbi: '10.11.9.0' }, { id: 'jf12', targetAbi: '12.2.0.0' }];
    assert.throws(() => addVersions(manifest(), { tag: 'v1.1.0', repo: 'o/r', timestamp: 't', changelog: 'c', builds: risky, checksums: checksums('1.1.0.0') }), /12\.0\.0\.0/);
});

test('the same version cannot be added twice, and checksums are required', () => {
    const m = manifest();
    addVersions(m, { tag: 'v1.0.0', repo: 'o/r', timestamp: 't', changelog: 'c', builds, checksums: checksums('1.0.0.0') });
    assert.throws(() => addVersions(m, { tag: 'v1.0.0', repo: 'o/r', timestamp: 't', changelog: 'c', builds, checksums: checksums('1.0.0.0') }), /already has/);
    assert.throws(() => addVersions(manifest(), { tag: 'v2.0.0', repo: 'o/r', timestamp: 't', changelog: 'c', builds, checksums: {} }), /MD5/);
});

// docs/REVIEW.md PIPE-2: the manifest entries come from the tag's build.yaml and release notes, not from main's.
test('manifest uses the build.yaml and release notes it is given, and bump writes the version', async () => {
    const dir = mkdtempSync(join(tmpdir(), 'rr-release-'));
    try {
        const tagBuilds = 'builds:\n  - id: "jf10.11"\n    framework: "net9.0"\n    targetAbi: "10.11.9.0"\n  - id: "jf12"\n    framework: "net10.0"\n    targetAbi: "12.0.0.0"\n';
        writeFileSync(join(dir, 'tag-build.yaml'), tagBuilds);
        writeFileSync(join(dir, 'release-notes.md'), notes);
        writeFileSync(join(dir, 'manifest.json'), JSON.stringify(manifest()));
        for (const id of ['jf10.11', 'jf12']) {
            writeFileSync(join(dir, `${zipName('1.1.0.0', id)}.md5`), 'a'.repeat(32) + '  x.zip\n');
        }

        await main(['manifest', '--tag', 'v1.1.0', '--repo', 'o/r', '--timestamp', 't',
            '--artifacts', dir, '--manifest', join(dir, 'manifest.json'),
            '--build-yaml', join(dir, 'tag-build.yaml'), '--notes', join(dir, 'release-notes.md')]);

        const written = JSON.parse(readFileSync(join(dir, 'manifest.json'), 'utf8'));
        assert.deepEqual(written[0].versions.map((v) => v.targetAbi), ['12.0.0.0', '10.11.9.0']);
        assert.equal(written[0].versions[0].changelog, '### Fixed\n- Something.');

        writeFileSync(join(dir, 'build.yaml'), 'version: "1.0.3.0"\n' + tagBuilds);
        await main(['bump', '--tag', 'v1.1.0', '--build-yaml', join(dir, 'build.yaml')]);
        assert.match(readFileSync(join(dir, 'build.yaml'), 'utf8'), /^version: "1\.1\.0\.0"\n/);
    } finally {
        rmSync(dir, { recursive: true, force: true });
    }
});

// Jellyfin shows the texts of manifest.json in the catalog and the ones of the zip (meta.json, from build.yaml) once the
// plugin is installed: they are kept by hand and must say the same.
function buildYamlText(key) {
    const yaml = readFileSync(new URL('../build.yaml', import.meta.url), 'utf8').replace(/\r\n/g, '\n');
    const scalar = new RegExp(`^${key}:[ \\t]*"([^"]*)"`, 'm').exec(yaml);
    if (scalar) {
        return scalar[1];
    }

    const folded = new RegExp(`^${key}:[ \\t]*>[ \\t]*\\n((?:[ \\t]+.*\\n?)+)`, 'm').exec(yaml);
    return folded ? folded[1].split('\n').map((line) => line.trim()).filter(Boolean).join(' ') : undefined;
}

test('the catalog entry (manifest.json) and the zip (build.yaml) carry the same name and texts', () => {
    const entry = JSON.parse(readFileSync(new URL('../manifest.json', import.meta.url), 'utf8'))[0];
    for (const key of ['guid', 'name', 'owner', 'category', 'overview', 'description', 'imageUrl']) {
        assert.ok(entry[key], `manifest.json: ${key}`);
        assert.equal(buildYamlText(key), entry[key], key);
    }
});

// The release notes are written by release-changelog-builder-action (v6.6, COMMIT mode) from .github/changelog.json.
// noteFor applies that file the way the action's source does (src/pr-collector/regexUtils.ts and src/transform.ts):
// a pattern becomes new RegExp(pattern, flags ?? 'gu'); a label is the commit title with the extractor's replacement,
// in lower case; a commit with an ignored label is left out; the transformers rewrite the title itself, before it is put
// into the commit template; a commit that matches no category goes to the first category without labels.
const changelog = JSON.parse(readFileSync(new URL('../.github/changelog.json', import.meta.url), 'utf8'));

function noteFor(title) {
    const regex = (rule) => new RegExp(rule.pattern.replace('\\\\', '\\'), rule.flags ?? 'gu');
    const labels = changelog.label_extractor.map((rule) => title.replace(regex(rule), rule.target || '').toLowerCase());
    if (changelog.ignore_labels.some((label) => labels.includes(label.toLowerCase()))) {
        return null;
    }

    const text = changelog.transformers.reduce((value, rule) => value.replace(regex(rule), rule.target || ''), title);
    const category = changelog.categories.find((c) => (c.labels || []).some((label) => labels.includes(label.toLowerCase())))
        || changelog.categories.find((c) => !(c.labels || []).length);
    return `${category.title}: ${changelog.commit_template.replace('#{{TITLE}}', text)}`;
}

test('release notes: feat is Added, fix and perf are Fixed, and the line carries no type or module prefix', () => {
    assert.equal(noteFor('feat(web): rate from poster hover'), '### Added: - rate from poster hover');
    assert.equal(noteFor('feat(quiz,api,config,web): taste quiz'), '### Added: - taste quiz');
    assert.equal(noteFor('feat!: new rating scale'), '### Added: - new rating scale');
    assert.equal(noteFor('fix(release): refuse to tag a commit'), '### Fixed: - refuse to tag a commit');
    assert.equal(noteFor('perf: list the library once'), '### Fixed: - list the library once');
    assert.equal(noteFor('fix: the word feat(web): inside a title stays'), '### Fixed: - the word feat(web): inside a title stays');
});

test('release notes: housekeeping commits are left out, with or without [skip ci] in front', () => {
    for (const type of ['build', 'chore', 'ci', 'docs', 'refactor', 'revert', 'style', 'test']) {
        assert.equal(noteFor(`${type}(scripts): something`), null, type);
        assert.equal(noteFor(`[skip ci] ${type}: something`), null, `[skip ci] ${type}`);
    }

    assert.equal(noteFor('chore: release v1.1.0 (manifest.json, build.yaml)'), null);
    assert.equal(noteFor('[skip ci] fix(web): shown, without the marker'), '### Fixed: - shown, without the marker');
});

test('release notes: a commit without a type goes under Other, unchanged', () => {
    assert.equal(noteFor('Update the quiz texts'), '### Other: - Update the quiz texts');
    assert.equal(noteFor('feature: not a known type'), '### Other: - feature: not a known type');
});

test('release notes: merge commits never reach the notes', () => {
    for (const title of ["Merge pull request #12 from someone/branch", "Merge branch 'main' into feature", "Merge remote-tracking branch 'origin/main'"]) {
        assert.ok(changelog.exclude_merge_branches.some((part) => title.includes(part)), title);
    }
});

// scripts/plain-notes.sh is what the workflows fall back to when the action fails, and what release.sh shows before
// tagging: the same commits as the action keeps, as a plain list.
test('plain notes: commit titles without housekeeping and without the prefix, oldest first', () => {
    const dir = mkdtempSync(join(tmpdir(), 'rr-notes-'));
    const git = (...args) => execFileSync('git', ['-C', dir, '-c', 'user.name=test', '-c', 'user.email=test@example.invalid', '-c', 'commit.gpgsign=false', ...args], { encoding: 'utf8' });
    try {
        git('init', '--quiet', '--initial-branch=main');
        git('commit', '--quiet', '--allow-empty', '-m', 'chore: start');
        git('tag', 'from');
        for (const title of ['feat(web): one', 'chore: two', '[skip ci] docs(readme): three', 'fix: four', '[skip ci] fix(quiz): five', 'Plain title', 'test(web): six']) {
            git('commit', '--quiet', '--allow-empty', '-m', title);
        }

        const script = fileURLToPath(new URL('./plain-notes.sh', import.meta.url));
        const run = (from, to) => execFileSync('bash', [script, from, to], { cwd: dir, encoding: 'utf8' });
        assert.equal(run('from', 'HEAD'), '- one\n- four\n- five\n- Plain title\n');
        assert.equal(run('HEAD', 'HEAD'), '');
        git('commit', '--quiet', '--allow-empty', '-m', 'ci: only housekeeping');
        assert.equal(run('HEAD~1', 'HEAD'), '');
    } finally {
        rmSync(dir, { recursive: true, force: true });
    }
});
