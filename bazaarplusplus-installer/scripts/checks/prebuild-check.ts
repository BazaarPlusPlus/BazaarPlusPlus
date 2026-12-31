import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import process from 'node:process';
import { parseArgs } from 'node:util';
import { runGit } from '../../../scripts/workspace/git-command.ts';
import {
  defaultTargetBuildPlatforms,
  resolveBuildPlatform
} from '../../../release/release-platforms.ts';
import { checkProductProjections } from '../../../release/projections.ts';
import { verifyPayloadBuild } from '../../../release/payload/payload.ts';
import type { TauriBuildPlatform } from '../../../release/release-platforms.ts';

export interface PrebuildCheckOptions {
  platformEnv?: string;
  releaseResources?: boolean;
  bindingsOnly?: boolean;
}

export function resolveTargetPlatforms(
  platformEnv: string | undefined
): TauriBuildPlatform[] {
  if (!platformEnv) {
    return defaultTargetBuildPlatforms();
  }

  const platform = resolveBuildPlatform(platformEnv);
  if (!platform) {
    throw new Error(`Unsupported TAURI_ENV_PLATFORM value: ${platformEnv}`);
  }

  return [platform];
}

export function macosTrampolineStubPath(rootDir: string): string {
  return path.join(
    rootDir,
    'src-tauri',
    'resources',
    'Trampoline',
    'macos',
    'bpp_launcher'
  );
}

export function assertMacosTrampolineStub(rootDir: string): void {
  return assertMacosTrampolineStubWith(rootDir, (stubPath) =>
    execFileSync('file', [stubPath], { encoding: 'utf8' })
  );
}

export function assertMacosTrampolineStubWith(
  rootDir: string,
  describeStub: (stubPath: string) => string
): void {
  const stubPath = macosTrampolineStubPath(rootDir);
  if (!fs.existsSync(stubPath)) {
    throw new Error(
      `Missing compiled macOS trampoline stub: ${stubPath}. ` +
        'Build src-tauri on macOS (build.rs compiles it from src-tauri/trampoline/bpp_launcher.c) before bundling.'
    );
  }

  const description = describeStub(stubPath);
  if (!/Mach-O 64-bit executable arm64/.test(description)) {
    throw new Error(
      `macOS trampoline stub is not arm64 Mach-O (${stubPath}): ${description.trim()}`
    );
  }
}

const generatedTypesDir = 'src/types/generated';

export function assertBindingsUpToDate(rootDir: string): void {
  console.log('Checking generated TypeScript binding freshness...');
  const porcelain = runGit(
    ['status', '--porcelain', '--untracked-files=all', '--', generatedTypesDir],
    { cwd: rootDir }
  ).trim();

  if (porcelain) {
    throw new Error(
      `Generated TypeScript bindings are out of date under ${generatedTypesDir}. ` +
        'Run bun run generate:bindings and commit all files under that directory.\n' +
        porcelain
    );
  }
}

export function runPrebuildCheck(
  rootDir: string,
  {
    platformEnv,
    releaseResources = true,
    bindingsOnly = false
  }: PrebuildCheckOptions = {}
): void {
  console.log('Running prebuild check...');
  assertBindingsUpToDate(rootDir);
  if (bindingsOnly) return;

  checkProductProjections(path.dirname(rootDir));
  if (!releaseResources) return;

  const platforms = resolveTargetPlatforms(platformEnv);
  for (const platform of platforms) {
    verifyPayloadBuild({
      workspaceRoot: path.dirname(rootDir),
      rootDir,
      platform
    });
  }

  // The compiled arm64 stub is only produced on (and needed by) a macOS build
  // host. Skip the check when cross-validating the macOS target from elsewhere.
  if (process.platform === 'darwin' && platforms.includes('macos')) {
    assertMacosTrampolineStub(rootDir);
  }
}

if (import.meta.main) {
  try {
    const { values } = parseArgs({
      args: process.argv.slice(2),
      strict: true,
      options: {
        'source-only': { type: 'boolean' },
        'bindings-only': { type: 'boolean' },
        platform: { type: 'string' }
      }
    });
    if (values.platform !== undefined && !values.platform) {
      throw new Error('--platform needs a value');
    }
    runPrebuildCheck(process.cwd(), {
      platformEnv: values.platform ?? process.env.TAURI_ENV_PLATFORM,
      releaseResources: values['source-only'] !== true,
      bindingsOnly: values['bindings-only'] === true
    });
    console.log('prebuild-check: ok');
  } catch (error) {
    const message = error instanceof Error ? error.message : String(error);
    console.error(`prebuild-check: ${message}`);
    process.exit(1);
  }
}
