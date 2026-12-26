import test from 'node:test';
import { createHash } from 'node:crypto';
import assert from 'node:assert/strict';

Object.assign(process.env, { TAG: 'v0.3.6', CNB_TOKEN: 'fake', GH_TOKEN: 'fake-gh' });
const { main, compare, packages, selectFeed } = await import('./sync-cnb.mjs');
const source = {
  tag_name: 'v0.3.6',
  assets: ['XelLauncher-0.3.6-Setup.exe', 'XelLauncher.v0.3.6-Portable.zip'].map(name =>
    ({ name, size: 3, browser_download_url: 'https://github.com/' + name }))
};

test('rejects incomplete or pre-release packages and compares numeric versions', () => {
  assert.throws(() => packages({ ...source, assets: [] }, source.tag_name));
  assert.throws(() => packages({ ...source, prerelease: true }, source.tag_name));
  assert.ok(compare('0.10.0', '0.9.9') > 0);
  assert.equal(compare('v0.3.6', '0.3.6.0'), 0);
});

const full = { PackageId: 'XelLauncher', Version: '0.3.6', Type: 'Full',
  FileName: 'XelLauncher-0.3.6-full.nupkg', Size: 3,
  SHA256: createHash('sha256').update('abc').digest('hex').toUpperCase() };
const delta = { ...full, Type: 'Delta', FileName: 'XelLauncher-0.3.6-delta.nupkg' };
const index = JSON.stringify({ Assets: [{ ...full, Version: '0.3.5' }, full, delta] });
const managed = { ...source, assets: [...source.assets, ...[full.FileName, delta.FileName, 'releases.win.json']
  .map(name => ({ name, size: name.endsWith('.json') ? Buffer.byteLength(index) : 3,
    browser_download_url: 'https://github.com/' + name }))] };

test('only publish matching stable packages, including optional deltas', () => {
  assert.equal(selectFeed({ Assets: [full] }, managed).length, 1);
  for (const entry of [{ FileName: '../bad' }, { PackageId: 'XelLauncherBeta' }, { Size: 5 }, { SHA256: 'bad' }])
    assert.throws(() => selectFeed({ Assets: [{ ...full, ...entry }] }, managed));
  assert.throws(() => selectFeed({ Assets: [full] }, source));
});

for (const build of [source, managed]) test('publish, retry, backfill, integrity: ' + build.assets.length, async t => {
  let release, uploads = 0, writes = 0, latest = source.tag_name, damaged = false;
  const files = new Map();
  t.mock.method(globalThis, 'fetch', async (url, opts) => {
    const path = url.pathname;
    if (url.hostname === 'api.github.com') {
      if (path.endsWith('/commits/refs/tags/v0.3.6')) return Response.json({ sha: 'a'.repeat(40) });
      return Response.json(path.endsWith('/latest') ? { tag_name: latest } : build);
    }
    if (url.hostname === 'api.cnb.cool') {
      assert.equal(opts.headers.Authorization, 'Bearer fake');
      assert.equal(opts.headers.Accept, 'application/vnd.cnb.api+json');
      if (path.includes('/tags/')) return release ? Response.json(release) : new Response('', { status: 404 });
      const form = JSON.parse(opts.body);
      if (path.endsWith('/releases')) {
        release = { ...form, id: '1', assets: [] };
        return Response.json(release, { status: 201 });
      }
      if (path.endsWith('/asset-upload-url')) {
        assert.equal(form.overwrite, false);
        return Response.json({ upload_url: 'https://storage.example/' + form.asset_name,
          verify_url: url.href.replace('asset-upload-url', 'asset-upload-confirmation/token/' + form.asset_name) });
      }
      assert.match(path, /asset-upload-confirmation/);
      release.assets.push({ name: path.split('/').at(-1) });
      return new Response('');
    }
    assert.equal(opts.headers?.Authorization, undefined);
    if (opts.method === 'PUT') {
      files.set(path.slice(1), await opts.body.text());
      uploads++;
    }
    if (url.hostname === 'cnb.cool') {
      const name = path.split('/').at(-1);
      const body = files.get(name);
      assert.ok(body);
      return new Response(damaged === name ? 'X' + body.slice(1) : body);
    }
    return new Response(path.endsWith('releases.win.json') ? index : 'abc');
  });
  const save = async manifest => {
    assert.equal(manifest.version, '0.3.6');
    assert.match(manifest.assets.portable.sha256, /^ba7816bf/);
    if (build === managed) {
      assert.deepEqual(JSON.parse(files.get('releases.win.json')).Assets, [full, delta]);
      assert.equal(manifest.assets.full.sha256, full.SHA256.toLowerCase());
      assert.equal(manifest.assets.delta.fileName, delta.FileName);
      assert.equal(manifest.assets.index.fileName, 'releases.win.json');
    }
    writes++;
  };
  await main(save);
  await main(save);
  assert.equal(uploads, build.assets.length + 2);
  const provenance = JSON.parse(files.get('release-provenance.json'));
  assert.equal(provenance.sourceCommit, 'a'.repeat(40));
  assert.equal(provenance.assets.portable.bytes, 3);
  const sums = files.get('SHA256SUMS-stable-0.3.6.txt');
  assert.equal(sums.trim().split('\n').length, build.assets.length + 1);
  for (const [name, data] of files) {
    if (!name.endsWith('.txt')) {
      assert.ok(sums.includes(createHash('sha256').update(data).digest('hex') + '  ' + name + '\n'));
    }
  }
  release.assets.pop();
  files.delete('SHA256SUMS-stable-0.3.6.txt');
  latest = 'v0.3.7';
  await main(save);
  assert.equal(uploads, build.assets.length + 3);
  latest = source.tag_name;
  for (damaged of files.keys()) await assert.rejects(main(save), /digest mismatch/);
  assert.equal(writes, 2);
});
