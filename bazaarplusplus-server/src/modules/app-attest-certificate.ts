import { toHex } from '../bundle/hex';

// https://www.apple.com/certificateauthority/Apple_App_Attestation_Root_CA.pem
const rootBase64 = `
MIICITCCAaegAwIBAgIQC/O+DvHN0uD7jG5yH2IXmDAKBggqhkjOPQQDAzBSMSYw
JAYDVQQDDB1BcHBsZSBBcHAgQXR0ZXN0YXRpb24gUm9vdCBDQTETMBEGA1UECgwK
QXBwbGUgSW5jLjETMBEGA1UECAwKQ2FsaWZvcm5pYTAeFw0yMDAzMTgxODMyNTNa
Fw00NTAzMTUwMDAwMDBaMFIxJjAkBgNVBAMMHUFwcGxlIEFwcCBBdHRlc3RhdGlv
biBSb290IENBMRMwEQYDVQQKDApBcHBsZSBJbmMuMRMwEQYDVQQIDApDYWxpZm9y
bmlhMHYwEAYHKoZIzj0CAQYFK4EEACIDYgAERTHhmLW07ATaFQIEVwTtT4dyctdh
NbJhFs/Ii2FdCgAHGbpphY3+d8qjuDngIN3WVhQUBHAoMeQ/cLiP1sOUtgjqK9au
Yen1mMEvRq9Sk3Jm5X8U62H+xTD3FE9TgS41o0IwQDAPBgNVHRMBAf8EBTADAQH/
MB0GA1UdDgQWBBSskRBTM72+aEH/pwyp5frq5eWKoTAOBgNVHQ8BAf8EBAMCAQYw
CgYIKoZIzj0EAwMDaAAwZQIwQgFGnByvsiVbpTKwSga0kP0e8EeDS4+sQmTvb7vn
53O5+FRXgeLhpJ06ysC5PrOyAjEAp5U4xDgEgllF7En3VcE3iexZZtKeYnpqtijV
oyFraWVIyd/dganmrduC1bmTBGwD
`;

function requireDer(condition: unknown): asserts condition {
  if (!condition)
    throw new Error('Invalid App Attest certificate or signature');
}

// Read only the definite-length DER structures used by App Attest.
class Der {
  private offset = 0;
  constructor(readonly bytes: Uint8Array) {}
  get done() {
    return this.offset === this.bytes.length;
  }
  get tag() {
    return this.bytes[this.offset];
  }
  read(tag: number) {
    const start = this.offset;
    requireDer(this.bytes[this.offset++] === tag);
    let length = this.bytes[this.offset++];
    if (length >= 128) {
      const width = length - 128;
      requireDer(width === 1 || width === 2);
      length = this.bytes[this.offset++];
      if (width === 2) length = length * 256 + this.bytes[this.offset++];
      requireDer(length >= (width === 1 ? 128 : 256));
    }
    const content = this.offset;
    this.offset += length;
    requireDer(this.offset <= this.bytes.length);
    return {
      raw: this.bytes.subarray(start, this.offset),
      value: this.bytes.subarray(content, this.offset)
    };
  }
  only(tag: number) {
    const item = this.read(tag);
    requireDer(this.done);
    return item.value;
  }
}

export function rawSignature(der: Uint8Array, size = 32) {
  const pair = new Der(new Der(der).only(0x30));
  const result = new Uint8Array(size * 2);
  for (const offset of [0, size]) {
    let n = pair.read(2).value;
    requireDer(n.length > 0 && n[0] < 128);
    if (n[0] === 0) {
      requireDer(n[1] >= 128);
      n = n.subarray(1);
    }
    requireDer(n.length <= size);
    result.set(n, offset + size - n.length);
  }
  requireDer(pair.done);
  return result;
}

function time(reader: Der) {
  const tag = reader.tag;
  requireDer(tag === 23 || tag === 24);
  let s = new TextDecoder().decode(reader.read(tag).value);
  if (tag === 23) s = (Number(s.slice(0, 2)) < 50 ? '20' : '19') + s;
  requireDer(/^\d{14}Z$/.test(s));
  const ms = Date.parse(
    `${s.slice(0, 4)}-${s.slice(4, 6)}-${s.slice(6, 8)}T${s.slice(8, 10)}:${s.slice(10, 12)}:${s.slice(12, 14)}Z`
  );
  requireDer(new Date(ms).toISOString().replace(/[-:T]|\.000/g, '') === s);
  return ms;
}

function certificate(bytes: Uint8Array, now: number) {
  const cert = new Der(new Der(bytes).only(0x30));
  const signed = cert.read(0x30);
  const algorithm = cert.read(0x30).value;
  const signature = cert.only(3);
  requireDer(signature[0] === 0);
  const tbs = new Der(signed.value);
  requireDer(toHex(tbs.read(0xa0).value) === '020102');
  tbs.read(2);
  requireDer(toHex(tbs.read(0x30).value) === toHex(algorithm));
  const issuer = toHex(tbs.read(0x30).raw);
  const validity = new Der(tbs.read(0x30).value);
  requireDer(time(validity) <= now && time(validity) >= now && validity.done);
  const subject = toHex(tbs.read(0x30).raw);
  const spki = new Der(tbs.read(0x30).value);
  const curve = toHex(spki.read(0x30).value);
  const publicBits = spki.only(3);
  requireDer(publicBits[0] === 0 && publicBits[1] === 4);
  const pub = publicBits.subarray(1);
  const extensions = new Der(new Der(tbs.only(0xa3)).only(0x30));
  const ext = new Map<string, Uint8Array>();
  while (!extensions.done) {
    const item = new Der(extensions.read(0x30).value);
    const id = toHex(item.read(6).value);
    requireDer(!ext.has(id));
    if (item.tag === 1) item.read(1);
    ext.set(id, item.only(4));
  }
  const constraints = ext.get('551d13');
  const basic = constraints && new Der(new Der(constraints).only(0x30));
  const ca = basic?.tag === 1 && toHex(basic.read(1).value) === 'ff';
  return {
    issuer,
    subject,
    ca,
    curve,
    pub,
    ext,
    algorithm: toHex(algorithm),
    signature: signature.subarray(1),
    signed: signed.raw
  };
}

type Certificate = ReturnType<typeof certificate>;
const p256 = '06072a8648ce3d020106082a8648ce3d030107';
const p384 = '06072a8648ce3d020106052b81040022';

async function verifyIssuer(child: Certificate, parent: Certificate) {
  requireDer(parent.ca && child.issuer === parent.subject);
  const usage = parent.ext.get('551d0f');
  if (usage) requireDer(new Der(usage).only(3)[1] & 4);
  requireDer(parent.curve === p256 || parent.curve === p384);
  const size = parent.curve === p256 ? 32 : 48;
  const key = await crypto.subtle.importKey(
    'raw',
    parent.pub,
    { name: 'ECDSA', namedCurve: size === 32 ? 'P-256' : 'P-384' },
    false,
    ['verify']
  );
  requireDer(
    child.algorithm === '06082a8648ce3d040302' ||
      child.algorithm === '06082a8648ce3d040303'
  );
  const hash = child.algorithm.endsWith('02') ? 'SHA-256' : 'SHA-384';
  requireDer(
    await crypto.subtle.verify(
      { name: 'ECDSA', hash },
      key,
      rawSignature(child.signature, size),
      child.signed
    )
  );
}

export async function credentialKey(
  leaf: Uint8Array,
  intermediate: Uint8Array,
  nonce: Uint8Array,
  now: number,
  root?: Uint8Array
) {
  const anchor = certificate(
    root ?? Uint8Array.from(atob(rootBase64), (c) => c.charCodeAt(0)),
    now
  );
  const issuer = certificate(intermediate, now);
  const credential = certificate(leaf, now);
  await verifyIssuer(issuer, anchor);
  await verifyIssuer(credential, issuer);
  requireDer(
    !credential.ca && credential.curve === p256 && credential.pub.length === 65
  );
  // 1.2.840.113635.100.8.2 contains SEQUENCE { [1] EXPLICIT OCTET STRING }.
  const extension = credential.ext.get('2a864886f763640802');
  requireDer(extension);
  const sequence = new Der(extension).only(0x30);
  const value = new Der(new Der(sequence).only(0xa1)).only(4);
  requireDer(toHex(value) === toHex(nonce));
  return credential.pub;
}
