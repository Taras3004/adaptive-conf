import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Subject } from 'rxjs';
import { PeerMessageType } from '../contracts/enums';
import { PeerMessage } from '../contracts/peer-message';
import { BackendCommand, BackendHubClient } from './backend-hub-client';
import { ControlChannel, ControlLink } from './control-channel';

// Маршрутизація To, пересилання, Ttl і дедуплікація з фейковими каналами (без WebRTC)
describe('ControlChannel (маршрутизація)', () => {
  const Self = 'A';
  let channel: ControlChannel;
  let delivered: PeerMessage[];
  let sent: Record<string, PeerMessage[]>;

  const link = (peerId: string): ControlLink => {
    sent[peerId] = [];
    return { send: (data) => sent[peerId].push(JSON.parse(data) as PeerMessage), close: () => undefined };
  };

  let seq = 0;
  const msg = (type: PeerMessageType, from: string, to: string | null, ttl = 2): PeerMessage => ({
    id: `m${++seq}`,
    from,
    to,
    type,
    epoch: 1,
    ttl,
    payload: '{}',
  });

  beforeEach(() => {
    delivered = [];
    sent = {};
    TestBed.configureTestingModule({
      providers: [
        {
          provide: BackendHubClient,
          useValue: {
            node: signal({ participantId: Self, displayName: 'A' }),
            toNetwork: new Subject<PeerMessage>(),
            commands: new Subject<BackendCommand>(),
            receiveFromNetwork: (m: PeerMessage) => {
              delivered.push(m);
              return Promise.resolve();
            },
            linkStateChanged: () => Promise.resolve(),
            getIceServers: () => Promise.resolve([]),
          },
        },
      ],
    });
    channel = TestBed.inject(ControlChannel);
    channel.attach('B', link('B'));
    channel.attach('C', link('C'));
  });

  it('To=null від свого Backend — усім прямим зв’язкам', () => {
    channel.send(msg('Heartbeat', Self, null));

    expect(sent['B']).toHaveLength(1);
    expect(sent['C']).toHaveLength(1);
  });

  it('To=X з прямим зв’язком — лише X, Ttl без змін', () => {
    channel.send(msg('MediaSignal', Self, 'B'));

    expect(sent['B'][0].ttl).toBe(2);
    expect(sent['C']).toHaveLength(0);
  });

  it('To=X без прямого зв’язку — flood з Ttl−1', () => {
    channel.send(msg('JoinResult', Self, 'D'));

    expect(sent['B'][0].ttl).toBe(1);
    expect(sent['C'][0].ttl).toBe(1);
  });

  it('Heartbeat не пересилається ніколи', () => {
    channel.send(msg('Heartbeat', Self, 'D'));
    channel.receive('B', JSON.stringify(msg('Heartbeat', 'B', 'D')));

    expect(sent['B']).toHaveLength(0);
    expect(sent['C']).toHaveLength(0);
  });

  it('вхідне To=null — у свій Backend і далі не пересилається', () => {
    channel.receive('B', JSON.stringify(msg('Heartbeat', 'B', null)));

    expect(delivered).toHaveLength(1);
    expect(sent['C']).toHaveLength(0);
  });

  it('вхідне To=self — у свій Backend', () => {
    channel.receive('B', JSON.stringify(msg('JoinResult', 'R', Self, 0)));

    expect(delivered.map((m) => m.type)).toEqual(['JoinResult']);
  });

  it('чуже з прямим зв’язком до адресата — переслати адресату, не в Backend', () => {
    channel.receive('B', JSON.stringify(msg('JoinRequest', 'B', 'C', 1)));

    expect(sent['C']).toHaveLength(1);
    expect(sent['B']).toHaveLength(0);
    expect(delivered).toHaveLength(0);
  });

  it('чуже без прямого зв’язку — flood усім, крім відправника, Ttl−1', () => {
    channel.receive('B', JSON.stringify(msg('MediaSignal', 'B', 'D', 2)));

    expect(sent['B']).toHaveLength(0);
    expect(sent['C'][0].ttl).toBe(1);
  });

  it('Ttl=0 без прямого зв’язку — відкинути', () => {
    channel.receive('B', JSON.stringify(msg('MediaSignal', 'B', 'D', 0)));

    expect(sent['C']).toHaveLength(0);
  });

  it('дублікат за Id відкидається', () => {
    const m = msg('Metrics', 'B', null);
    channel.receive('B', JSON.stringify(m));
    channel.receive('C', JSON.stringify(m));

    expect(delivered).toHaveLength(1);
  });

  it('власне повідомлення, що повернулося flood-ом, відкидається', () => {
    const m = msg('MediaSignal', Self, 'D');
    channel.send(m);
    channel.receive('B', JSON.stringify({ ...m, ttl: 1 }));

    expect(sent['C']).toHaveLength(1); // лише початкове
  });
});
