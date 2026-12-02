export function isWindowsPlatform(): boolean {
  return (
    typeof navigator !== 'undefined' && navigator.userAgent.includes('Windows')
  );
}
