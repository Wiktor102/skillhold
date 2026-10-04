export function releaseOrigin(value: string): string | null {
  try {
    const url = new URL(value);
    if (
      url.protocol !== 'https:' ||
      url.username ||
      url.password ||
      url.search ||
      url.hash ||
      !/^https:\/\/[a-zA-Z0-9.:[\]-]+(?:\/[a-zA-Z0-9._~/-]*)?$/.test(value)
    ) {
      return null;
    }
    return url.href.replace(/\/$/, '');
  } catch {
    return null;
  }
}
