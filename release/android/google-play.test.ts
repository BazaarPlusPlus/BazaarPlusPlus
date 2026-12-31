import { expect, test } from 'vite-plus/test';
import { comparePlayListing } from './google-play.ts';

const versionFields = '[[["1.0.10"]],[[[36]],[[[25,"7.1"]]]]]';
const details = (fields: string) =>
  `<script>AF_initDataCallback({key: 'ds:5', hash: '9', data:[${fields}], sideChannel: {}});</script>`;

test.each([
  ['1.0.9', true],
  ['1.0.10', false],
  ['1.0.11', false]
])(
  'compares the Play version with locked version %s',
  (lockedVersion, newer) => {
    const html = `<script>${versionFields.replace('1.0.10', '9.9.9')}</script>${details(versionFields)}`;
    expect(comparePlayListing(html, lockedVersion)).toEqual({
      storeVersion: '1.0.10',
      lockedVersion,
      newer
    });
  }
);

test.each([details('null'), details(`${versionFields},${versionFields}`)])(
  'rejects a missing or ambiguous Play version',
  (html) =>
    expect(() => comparePlayListing(html, '1.0.9')).toThrow(
      'Could not identify one version'
    )
);
