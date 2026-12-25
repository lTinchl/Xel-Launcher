import { createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { rmSync, createWriteStream, openAsBlob, readFileSync, writeFileSync, existsSync, mkdtempSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { pipeline } from 'node:stream/promises';
import { pathToFileURL } from 'node:url';

const repo = 'Tinch.bit/Xel-Launcher';
const api = 'https://api.cnb.cool/' + repo + '/-/releases';
const gh = 'https://api.github.com/repos/lTinchl/Xel-Launcher/releases';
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

async function mirror(asset, release, dir) {
  const { name, size, browser_download_url: githubUrl } = asset;
  const file = join(dir, name);
  console.log('Downloading ' + name);
  const sha256 = await digest(githubUrl, size, file);
  if (asset.digest) check(asset.digest === 'sha256:' + sha256, 'GitHub digest mismatch');
  const existing = release.assets?.find(a => a.name === name || a.path === name);
  if (!existing) {
    console.log('Uploading ' + name);
    const { upload_url, verify_url } = await cnb(api + '/' + release.id + '/asset-upload-url',
      { asset_name: name, size, overwrite: false, ttl: 0 });
    await request(upload_url, { method: 'PUT', body: await openAsBlob(file), redirect: 'error' });
    check(verify_url?.includes('/asset-upload-confirmation/'), 'Missing upload confirmation URL');
    await cnb(verify_url, {});
  }
  const cnbUrl = 'https://cnb.cool/' + repo + '/-/releases/download/' + TAG + '/' + name;
  console.log('Checking public download ' + name);
  check(await digest(cnbUrl, size) === sha256, 'CNB digest mismatch, refusing to update latest.json');
  return { fileName: name, size, sha256, githubUrl, cnbUrl };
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
  if ((await github('/latest')).tag_name === TAG) git('-C', 'manifest', 'push', 'origin', 'HEAD:main');
}

export async function main(writeManifest = publish) {
  check(CNB_TOKEN && GH_TOKEN, 'Missing CNB_TOKEN or GH_TOKEN');
  check(/^v\d+\.\d+\.\d+(\.\d+)?$/.test(TAG), 'Expected tag like v0.3.6');
  const source = await github('/tags/' + TAG);
  const [setup, portable] = packages(source, TAG);
  const latest = (await github('/latest')).tag_name === TAG;
  const release = await cnb(api + '/tags/' + TAG, undefined, true) ?? await cnb(api, {
    tag_name: TAG, target_commitish: 'main', name: source.name || TAG,
    body: source.body || '', make_latest: String(latest), draft: false, prerelease: false
  });
  check(release.id && release.tag_name === TAG && !release.draft && !release.prerelease, 'Invalid CNB release');
  const dir = mkdtempSync(join(tmpdir(), 'xel-sync-'));
  try {
    const assets = { setup: await mirror(setup, release, dir), portable: await mirror(portable, release, dir) };
    if (latest) await writeManifest({ schema: 1, product: 'XelLauncher', version: TAG.slice(1),
      releaseNotes: source.body || '', mandatory: false, assets }, dir);
    console.log('Verified both CNB packages for ' + TAG);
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
