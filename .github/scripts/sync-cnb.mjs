import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { rmSync, createWriteStream, openAsBlob, readFileSync, writeFileSync, existsSync, mkdtempSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { pipeline } from 'node:stream/promises';
import { pathToFileURL } from 'node:url';

const repo = 'Tinch.bit/Xel-Launcher';
const api = 'https://api.cnb.cool/' + repo + '/-/releases';
const gh = 'https://api.github.com/repos/lTinchl/Xel-Launcher';
const { TAG, CNB_TOKEN, GH_TOKEN } = process.env;

function check(ok, message) {
  if (!ok) throw new Error(message);
}

export function compare(a, b) {
  const parts = v => {
    check(/^v?\d+\.\d+\.\d+(\.\d+)?$/.test(v), 'Invalid stable version');
    return v.replace(/^v/, '').split('.').map(Number);
  };
  const x = parts(a), y = parts(b);
  for (let i = 0; i < 4; i++) {
    const diff = (x[i] ?? 0) - (y[i] ?? 0);
    if (diff) return diff;
  }
  return 0;
}

export function packages(release, tag) {
  check(!release.draft && !release.prerelease && release.tag_name === tag, 'Expected published stable release');
  return ['Setup.exe', 'Portable.zip'].map(suffix => {
    const names = ['-', '.', '-v', '.v'].map(sep => 'XelLauncher' + sep + tag.slice(1) + '-' + suffix);
    const matches = release.assets.filter(a => names.includes(a.name));
    check(matches.length === 1 && matches[0].size > 0, 'Expected exactly one ' + suffix);
    return matches[0];
  });
}

async function request(url, options = {}, missing = false) {
  const u = new URL(url);
  check(u.protocol === 'https:', 'HTTPS required');
  const response = await fetch(u, options);
  if (missing && response.status === 404) return null;
  check(response.ok, u.hostname + ' ' + (options.method || 'GET') + ' HTTP ' + response.status);
  return response;
}

async function cnb(url, data, missing) {
  const target = new URL(url, api + '/');
  check(target.href.startsWith(api + '/') || target.href === api, 'Unexpected CNB API URL');
  const response = await request(target, {
    redirect: 'error',
    headers: {
      Authorization: 'Bearer ' + CNB_TOKEN,
      Accept: 'application/vnd.cnb.api+json',
      'Content-Type': 'application/json'
    },
    method: data ? 'POST' : 'GET',
    body: JSON.stringify(data)
  }, missing);
  if (!response) return null;
  const text = await response.text();
  return text ? JSON.parse(text) : {};
}

async function github(path) {
  return (await request(gh + path, {
    headers: { Authorization: 'Bearer ' + GH_TOKEN }, redirect: 'error'
  })).json();
}

async function digest(url, size, file) {
  const response = await request(url);
  const hash = createHash('sha256');
  let bytes = 0;
  async function* chunks() {
    for await (const chunk of response.body) {
      bytes += chunk.length;
      check(bytes <= size, 'Oversized download');
      hash.update(chunk);
      if (file) yield chunk;
    }
    check(bytes === size, 'Incomplete download');
  }
  if (file) await pipeline(chunks(), createWriteStream(file, { flags: 'wx' }));
  else await chunks().next();
  return hash.digest('hex');
}

async function mirror(asset, release, dir, expectedHash) {
  const { name, size, browser_download_url: githubUrl } = asset;
  const file = join(dir, name);
  console.log('Downloading ' + name);
  const sha256 = await digest(githubUrl, size, file);
  if (expectedHash) check(expectedHash === sha256, 'Velopack digest mismatch');
  if (asset.digest) check(asset.digest === 'sha256:' + sha256, 'GitHub digest mismatch');
  const cnbUrl = await uploadVerified(release, name, await openAsBlob(file), sha256);
  return { fileName: name, size, sha256, githubUrl, cnbUrl };
}

// GitHub feeds may contain earlier versions. CNB serves each tag from its own
// attachment directory, so only advertise files available under that tag.
export function selectFeed(feed, source) {
  const version = source.tag_name.slice(1);
  const entries = feed.Assets.filter(a => a.Version === version);
  check(entries.filter(a => a.Type === 'Full').length === 1 &&
    entries.filter(a => a.Type === 'Delta').length <= 1, 'Invalid Velopack release');
  return entries.map(entry => {
    const suffix = entry.Type === 'Full' ? 'full' : 'delta';
    check(['Full', 'Delta'].includes(entry.Type) && entry.PackageId === 'XelLauncher' &&
      entry.FileName === 'XelLauncher-' + version + '-' + suffix + '.nupkg' &&
      /^[a-f0-9]{64}$/i.test(entry.SHA256) && Number.isSafeInteger(entry.Size) && entry.Size > 0,
      'Invalid Velopack asset');
    const asset = source.assets.find(a => a.name === entry.FileName);
    check(asset && asset.size === entry.Size, 'Missing or truncated ' + entry.FileName);
    return { suffix, entry, asset };
  });
}

async function mirrorFeed(source, release, dir, assets) {
  const index = source.assets.find(a => a.name === 'releases.win.json');
  if (!index) {
    check(compare(TAG, '0.3.7') < 0, 'Missing releases.win.json');
    return; // Legacy releases predate Velopack.
  }
  check(index.size > 0 && index.size <= 8 * 1024 * 1024, 'Invalid index size');
  const file = join(dir, index.name);
  const sha = await digest(index.browser_download_url, index.size, file);
  if (index.digest) check(index.digest === 'sha256:' + sha, 'Index digest mismatch');
  const selected = selectFeed(JSON.parse(readFileSync(file, 'utf8')), source);
  for (const { suffix, entry, asset } of selected)
    assets[suffix] = await mirror(asset, release, dir, entry.SHA256.toLowerCase());
  const body = JSON.stringify({ Assets: selected.map(a => a.entry) });
  const blob = new Blob([body]);
  const sha256 = createHash('sha256').update(body).digest('hex');
  const cnbUrl = await uploadVerified(release, index.name, blob, sha256);
  assets.index = { fileName: index.name, size: blob.size, sha256, cnbUrl };
}

async function uploadVerified(release, name, blob, sha256) {
  const size = blob.size;
  const existing = release.assets?.find(a => a.name === name || a.path === name);
  if (!existing) {
    console.log('Uploading ' + name);
    const { upload_url, verify_url } = await cnb(api + '/' + release.id + '/asset-upload-url',
      { asset_name: name, size, overwrite: false, ttl: 0 });
    await request(upload_url, { method: 'PUT', body: blob, redirect: 'error' });
    check(verify_url?.includes('/asset-upload-confirmation/'), 'Missing upload confirmation URL');
    await cnb(verify_url, {});
  }
  const cnbUrl = 'https://cnb.cool/' + repo + '/-/releases/download/' + TAG + '/' + name;
  console.log('Checking public download ' + name);
  check(await digest(cnbUrl, size) === sha256, 'CNB digest mismatch, refusing to update latest.json');
  return cnbUrl;
}

async function publishEvidence(release, assets, commit) {
  const version = TAG.slice(1);
  const packages = Object.values(assets);
  // Only include data stable across retries, including historical backfills.
  const evidence = {
    schema: 1, product: 'XelLauncher', version,
    sourceRepository: 'https://github.com/lTinchl/Xel-Launcher',
    sourceTag: TAG, sourceCommit: commit,
    assets: Object.fromEntries(Object.entries(assets).map(([key, a]) =>
      [key, { fileName: a.fileName, bytes: a.size, sha256: a.sha256 }]))
  };
  const json = JSON.stringify(evidence, null, 2) + '\n';
  const hash = text => createHash('sha256').update(text).digest('hex');
  const name = 'release-provenance.json';
  await uploadVerified(release, name, new Blob([json]), hash(json));
  const sums = [...packages, { fileName: name, sha256: hash(json) }]
    .map(a => a.sha256 + '  ' + a.fileName + '\n').join('');
  await uploadVerified(release, 'SHA256SUMS-stable-' + version + '.txt', new Blob([sums]), hash(sums));
}

async function publish(manifest, dir) {
  const auth = Buffer.from('cnb:' + CNB_TOKEN).toString('base64');
  console.log('::add-mask::' + auth);
  const git = (...args) => execFileSync('git', args, {
    cwd: dir, stdio: ['ignore', 'pipe', 'inherit'],
    env: { PATH: process.env.PATH, HOME: dir, GIT_TERMINAL_PROMPT: '0',
      GIT_CONFIG_COUNT: '1', GIT_CONFIG_KEY_0: 'http.https://cnb.cool/.extraheader',
      GIT_CONFIG_VALUE_0: 'Authorization: Basic ' + auth }
  });
  git('clone', '--depth=1', '--branch=main', 'https://cnb.cool/' + repo + '.git', 'manifest');
  const path = join(dir, 'manifest', 'latest.json');
  const json = JSON.stringify(manifest, null, 2) + '\n';
  if (existsSync(path)) {
    const old = readFileSync(path, 'utf8');
    if (old === json || compare(JSON.parse(old).version, manifest.version) > 0) return;
  }
  check(!existsSync(path + '.sig'), 'Existing signature requires a signing workflow');
  writeFileSync(path, json);
  git('-C', 'manifest', 'add', 'latest.json');
  git('-C', 'manifest', '-c', 'user.name=Tinch', '-c', 'user.email=tinch@users.invalid',
    'commit', '-m', 'chore: publish ' + TAG + ' update manifest');
  if ((await github('/releases/latest')).tag_name === TAG) git('-C', 'manifest', 'push', 'origin', 'HEAD:main');
}

export async function main(writeManifest = publish) {
  check(CNB_TOKEN && GH_TOKEN, 'Missing CNB_TOKEN or GH_TOKEN');
  check(/^v\d+\.\d+\.\d+(\.\d+)?$/.test(TAG), 'Expected tag like v0.3.6');
  check(/^[!-~]+$/.test(CNB_TOKEN), 'CNB_TOKEN must contain only the raw token, without spaces or labels');
  const source = await github('/releases/tags/' + TAG);
  const [setup, portable] = packages(source, TAG);
  const latest = (await github('/releases/latest')).tag_name === TAG;
  const { sha } = await github('/commits/refs/tags/' + TAG);
  check(/^[0-9a-f]{40}$/.test(sha), 'Unable to resolve release tag commit');
  const release = await cnb(api + '/tags/' + TAG, undefined, true) ?? await cnb(api, {
    tag_name: TAG, target_commitish: 'main', name: source.name || TAG,
    body: source.body || '', make_latest: String(latest), draft: false, prerelease: false
  });
  check(release.id && release.tag_name === TAG && !release.draft && !release.prerelease, 'Invalid CNB release');
  const dir = mkdtempSync(join(tmpdir(), 'xel-sync-'));
  try {
    const assets = { setup: await mirror(setup, release, dir), portable: await mirror(portable, release, dir) };
    await mirrorFeed(source, release, dir, assets);
    await publishEvidence(release, assets, sha);
    if (latest) await writeManifest({ schema: 1, product: 'XelLauncher', version: TAG.slice(1),
      releaseNotes: source.body || '', publishedAt: source.published_at, mandatory: false, assets }, dir);
    console.log('Verified CNB release assets for ' + TAG);
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
}

if (import.meta.url === pathToFileURL(process.argv[1]).href) {
  main().catch(error => {
    console.error(error.message.replaceAll(CNB_TOKEN || '***', '***'));
    process.exitCode = 1;
  });
}
