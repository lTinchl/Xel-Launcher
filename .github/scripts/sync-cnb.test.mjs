import test from 'node:test';
import assert from 'node:assert/strict';

Object.assign(process.env, { TAG: 'v0.3.6', CNB_TOKEN: 'fake', GH_TOKEN: 'fake-gh' });
const { main, compare, packages } = await import('./sync-cnb.mjs');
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

test('publish, retry, historical sync and integrity failure', async t => {
  let release, uploads = 0, writes = 0, latest = source.tag_name, damaged = false;
  t.mock.method(globalThis, 'fetch', async (url, opts) => {
    const path = url.pathname;
    if (url.hostname === 'api.github.com') {
      return Response.json(path.endsWith('/latest') ? { tag_name: latest } : source);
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
        return Response.json({ upload_url: 'https://storage.example/file',
          verify_url: url.href.replace('asset-upload-url', 'asset-upload-confirmation/token/' + form.asset_name) });
      }
      assert.match(path, /asset-upload-confirmation/);
      release.assets.push({ name: path.split('/').at(-1) });
      return new Response('');
    }
    assert.equal(opts.headers?.Authorization, undefined);
    if (opts.method === 'PUT') {
      assert.equal(await opts.body.text(), 'abc');
      uploads++;
    }
    return new Response(damaged && url.hostname === 'cnb.cool' ? 'xyz' : 'abc');
  });
  const save = async manifest => {
    assert.equal(manifest.version, '0.3.6');
    assert.match(manifest.assets.portable.sha256, /^ba7816bf/);
    writes++;
  };
  await main(save);
  await main(save);
  assert.equal(uploads, 2);
  latest = 'v0.3.7';
  await main(save);
  latest = source.tag_name;
  damaged = true;
  await assert.rejects(main(save), /digest mismatch/);
  assert.equal(writes, 2);
});
