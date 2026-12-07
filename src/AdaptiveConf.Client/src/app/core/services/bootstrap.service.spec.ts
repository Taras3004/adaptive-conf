import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { BackendHubClient } from './backend-hub-client';
import { BootstrapError, BootstrapService, ExchangePayload, fromBase64Url, toBase64Url } from './bootstrap.service';
import { ControlChannel } from './control-channel';

const RoomCode = 'K7P2QX';

describe('BootstrapService (рядок offer/answer)', () => {
  let service: BootstrapService;
  let seq = 0;

  const payload = (overrides: Partial<ExchangePayload> = {}): ExchangePayload => ({
    v: 1,
    type: 'offer',
    inviteId: `invite-${++seq}`,
    roomCode: RoomCode,
    participantId: '11111111-1111-1111-1111-111111111111',
    displayName: 'Alice',
    sdp: 'v=0\r\no=- 1 2 IN IP4 127.0.0.1\r\na=candidate:1 1 udp 2122260223 192.168.1.11 50000 typ host\r\n'.repeat(15),
    ...overrides,
  });

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        { provide: BackendHubClient, useValue: { node: signal({ participantId: 'self', displayName: 'Self' }) } },
        { provide: ControlChannel, useValue: {} },
      ],
    });
    service = TestBed.inject(BootstrapService);
  });

  it('round-trip: що запакували, те й розпакували; рядок стиснутий', async () => {
    const original = payload();
    const text = await service.seal(original);

    expect(text.startsWith('ACONF1.')).toBe(true);
    expect(text.length).toBeLessThan(JSON.stringify(original).length);
    await expect(service.open(text, 'offer')).resolves.toEqual(original);
  });

  it('обрізаний або пошкоджений рядок → помилка', async () => {
    const text = await service.seal(payload());
    const bytes = fromBase64Url(text.substring('ACONF1.'.length));

    await expect(service.open(text.substring(0, text.length / 2), 'offer')).rejects.toThrow(BootstrapError);
    await expect(service.open('ACONF1.' + toBase64Url(bytes.map((b) => b ^ 0x5a)), 'offer')).rejects.toThrow(BootstrapError);
  });

  it('повторне використання → помилка', async () => {
    const text = await service.seal(payload());

    await service.open(text, 'offer');
    await expect(service.open(text, 'offer')).rejects.toThrow(/використано/);
  });

  it('answer, поданий як offer (і навпаки) → помилка', async () => {
    const answer = await service.seal(payload({ type: 'answer' }));
    const offer = await service.seal(payload({ type: 'offer' }));

    await expect(service.open(answer, 'offer')).rejects.toThrow(/потрібен offer/);
    await expect(service.open(offer, 'answer')).rejects.toThrow(/потрібен answer/);
  });

  it('answer на чуже або вже використане запрошення → помилка', async () => {
    const answer = await service.seal(payload({ type: 'answer', inviteId: 'unknown' }));

    await expect(service.acceptAnswer(answer)).rejects.toThrow(/не знайдено/);
  });

  it('не рядок AdaptiveConf → помилка', async () => {
    await expect(service.open('v=0 o=- 1 2 IN IP4', 'offer')).rejects.toThrow(/ACONF1/);
  });
});
