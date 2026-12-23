// Tests for scripts/release.mjs: node --test scripts/release.test.mjs
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { addVersions, extractNotes, main, readBuilds, versionFromTag, zipName } from './release.mjs';

const changelog = `# Changelog

## [Unreleased]

## [1.1.0] - 2027-01-10
### Fixed
- Something.

## [1.0.0] - 2026-12-01
### Added
- First release.
`;

const builds = [
    { id: 'jf10.11', targetAbi: '10.11.9.0' },
    { id: 'jf12', targetAbi: '12.0.0.0' },
];

function manifest() {
    return [{ guid: 'g', name: 'Ratings & Recommendations', versions: [] }];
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

test('release notes are the section of the version', () => {
    assert.equal(extractNotes(changelog, '1.1.0'), '### Fixed\n- Something.');
    assert.equal(extractNotes(changelog, '1.0.0'), '### Added\n- First release.');
    assert.throws(() => extractNotes(changelog, '2.0.0'), /no "## \[2.0.0\]" section/);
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

// docs/REVIEW.md PIPE-2: the manifest entries come from the tag's build.yaml and CHANGELOG.md, not from main's.
test('manifest uses the build.yaml and CHANGELOG.md it is given', async () => {
    const dir = mkdtempSync(join(tmpdir(), 'rr-release-'));
    try {
        const tagBuilds = 'builds:\n  - id: "jf10.11"\n    framework: "net9.0"\n    targetAbi: "10.11.9.0"\n  - id: "jf12"\n    framework: "net10.0"\n    targetAbi: "12.0.0.0"\n';
        writeFileSync(join(dir, 'tag-build.yaml'), tagBuilds);
        writeFileSync(join(dir, 'tag-CHANGELOG.md'), changelog);
        writeFileSync(join(dir, 'manifest.json'), JSON.stringify(manifest()));
        for (const id of ['jf10.11', 'jf12']) {
            writeFileSync(join(dir, `${zipName('1.1.0.0', id)}.md5`), 'a'.repeat(32) + '  x.zip\n');
        }

        await main(['manifest', '--tag', 'v1.1.0', '--repo', 'o/r', '--timestamp', 't',
            '--artifacts', dir, '--manifest', join(dir, 'manifest.json'),
            '--build-yaml', join(dir, 'tag-build.yaml'), '--changelog', join(dir, 'tag-CHANGELOG.md')]);

        const written = JSON.parse(readFileSync(join(dir, 'manifest.json'), 'utf8'));
        assert.deepEqual(written[0].versions.map((v) => v.targetAbi), ['12.0.0.0', '10.11.9.0']);
        assert.match(written[0].versions[0].changelog, /Something/);
    } finally {
        rmSync(dir, { recursive: true, force: true });
    }
});