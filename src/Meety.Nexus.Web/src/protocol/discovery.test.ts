import { describe, expect, it, vi } from 'vitest';
import { Api } from './api';
import { compareVersions, fit, isDiscovery, type Discovery } from './discovery';

const document = (desktop?: Discovery['clients']['desktop']): Discovery => ({
  format: 1,
  product: 'meety-nexus',
  server: { version: '0.5.0', commit: 'abc' },
  apis: { client: { base: '/api/v1', contract: '0.5', oldest: '0.5' } },
  clients: { web: { url: 'https://nexus.example.com/' }, ...(desktop ? { desktop } : {}) },
  links: {},
});

describe('discovery', () => {
  it('compares versions by their numbers, a suffix before the same release', () => {
    expect(compareVersions('0.10.0', '0.9.9')).toBe(1);
    expect(compareVersions('0.5', '0.5.0')).toBe(0);
    expect(compareVersions('0.2.0-dev', '0.2.0')).toBe(-1);
    expect(compareVersions('0.2.0+abc', '0.2.0')).toBe(0);
    expect(compareVersions('nonsense', '0.0.1')).toBe(-1);
  });

  it('says update, notice or fits, and whether the server is older', () => {
    const release = { minimum: '0.2.0', recommended: '0.2.3', downloads: [] };
    expect(fit(document(release), 'desktop', '0.1.9').verdict).toBe('update');
    expect(fit(document(release), 'desktop', '0.2.1').verdict).toBe('notice');
    expect(fit(document(release), 'desktop', '0.2.3')).toEqual({
      verdict: 'fits',
      serverOlder: false,
      release,
    });
    expect(fit(document(), 'desktop', '0.0.1', '0.4').verdict).toBe('update');
    expect(fit(document(), 'desktop', '0.2.0', '0.6')).toEqual({
      verdict: 'fits',
      serverOlder: true,
    });
  });

  it('accepts later formats that kept format 1, and nothing else', () => {
    expect(isDiscovery({ ...document(), format: 2, more: true })).toBe(true);
    expect(isDiscovery({ ...document(), product: 'other' })).toBe(false);
    expect(isDiscovery({ ...document(), clients: { web: {} } })).toBe(false);
  });

  it('reads the document, and null from a server before it', async () => {
    const fetch = vi
      .fn<typeof globalThis.fetch>()
      .mockResolvedValueOnce(Response.json(document()))
      .mockResolvedValueOnce(new Response(null, { status: 404 }));
    const api = new Api({ baseUrl: 'https://nexus.example.com', fetch });
    expect(await api.discovery()).toEqual(document());
    expect(await api.discovery()).toBeNull();
    expect(fetch.mock.calls[0]?.[0]).toBe('https://nexus.example.com/.well-known/meety-nexus');
  });

  it('names the client and its contract with every request of the API', async () => {
    const fetch = vi
      .fn<typeof globalThis.fetch>()
      .mockResolvedValue(Response.json({ byEmail: true }));
    await new Api({ fetch, client: 'desktop/0.2.0', token: 't' }).signInByEmail();
    const headers = fetch.mock.calls[0]?.[1]?.headers as Record<string, string>;
    expect(headers['Nexus-Client']).toBe('desktop/0.2.0 contract=0.5');
    expect(headers.Authorization).toBe('Bearer t');
  });
});
