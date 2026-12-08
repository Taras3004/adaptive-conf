// Спільний хелпер для ControlChannel і BootstrapService (не третій власник з'єднань)

export const IceGatheringTimeoutMs = 4000;

// Non-trickle: SDP серіалізується лише після завершення збору ICE (або тайм-ауту ~4 с)
export function waitForIceGathering(pc: RTCPeerConnection, timeoutMs = IceGatheringTimeoutMs): Promise<void> {
  if (pc.iceGatheringState === 'complete') {
    return Promise.resolve();
  }

  return new Promise((resolve) => {
    const done = (): void => {
      clearTimeout(timer);
      pc.removeEventListener('icegatheringstatechange', onChange);
      resolve();
    };
    const onChange = (): void => {
      if (pc.iceGatheringState === 'complete') {
        done();
      }
    };
    // Debug (було): const timer = setTimeout(done, timeoutMs);
    const timer = setTimeout(() => {
      console.warn(`[ice] gathering timed out after ${timeoutMs} ms, SDP may lack srflx candidates`); // Debug
      done();
    }, timeoutMs);
    pc.addEventListener('icegatheringstatechange', onChange);
  });
}

// Debug (було): export function waitForOpen(channel: RTCDataChannel, timeoutMs: number): Promise<void> {
export function waitForOpen(channel: RTCDataChannel, timeoutMs: number, pc?: RTCPeerConnection, label = 'control'): Promise<void> {
  if (channel.readyState === 'open') {
    return Promise.resolve();
  }

  return new Promise((resolve, reject) => {
    const cleanup = (): void => {
      clearTimeout(timer);
      channel.removeEventListener('open', onOpen);
      channel.removeEventListener('close', onClose);
    };
    const onOpen = (): void => {
      cleanup();
      resolve();
    };
    const onClose = (): void => {
      cleanup();
      reject(new Error('Control channel closed before opening'));
    };
    const timer = setTimeout(() => {
      cleanup();
      // Debug: begin
      if (pc) {
        dumpIceStats(pc, label).catch((err: unknown) => console.error(`[ice ${label}] stats dump failed`, err));
      }
      // Debug: end
      reject(new Error(`Control channel did not open in ${timeoutMs / 1000} s (probably NAT)`));
    }, timeoutMs);
    channel.addEventListener('open', onOpen);
    channel.addEventListener('close', onClose);
  });
}

export function shortId(id: string): string {
  return id.substring(0, 8);
}

// Debug: begin
// Діагностика ICE у консоль браузера (лише локально: не в бекенд, SQLite, аудит). Прибрати після діагнозу.
interface IceStat {
  id: string;
  type: string;
  candidateType?: string;
  protocol?: string;
  address?: string;
  ip?: string;
  port?: number;
  state?: string;
  nominated?: boolean;
  localCandidateId?: string;
  remoteCandidateId?: string;
  requestsSent?: number;
  responsesReceived?: number;
  requestsReceived?: number;
  responsesSent?: number;
  currentRoundTripTime?: number;
}

export function traceIce(pc: RTCPeerConnection, label: string): void {
  const start = performance.now();
  const log = (...args: unknown[]): void => console.log(`[ice ${label} +${Math.round(performance.now() - start)}ms]`, ...args);

  log('created');
  pc.addEventListener('icecandidate', (event) => {
    const c = event.candidate;
    if (c) {
      log('local candidate', c.type, c.protocol, `${c.address ?? '?'}:${c.port ?? '?'}`);
    } else {
      log('local candidates complete');
    }
  });
  pc.addEventListener('icecandidateerror', (event) => {
    const e = event as RTCPeerConnectionIceErrorEvent;
    console.warn(`[ice ${label}] candidate error`, e.url, e.errorCode, e.errorText);
  });
  pc.addEventListener('icegatheringstatechange', () => log('gathering', pc.iceGatheringState));
  pc.addEventListener('iceconnectionstatechange', () => log('ice', pc.iceConnectionState));

  // Пари кандидатів кожні 5 с, поки триває перевірка: після failed Chrome їх прибирає зі статистики
  const timer = setInterval(() => {
    if (pc.connectionState === 'closed' || pc.iceConnectionState === 'connected' || pc.iceConnectionState === 'completed') {
      if (pc.connectionState === 'closed') {
        clearInterval(timer);
      }
      return;
    }
    if (pc.iceConnectionState === 'checking' || pc.iceConnectionState === 'disconnected') {
      dumpIceStats(pc, label).catch((err: unknown) => console.error(`[ice ${label}] stats dump failed`, err));
    }
  }, 5000);
  pc.addEventListener('connectionstatechange', () => {
    log('connection', pc.connectionState);
    if (pc.connectionState === 'failed') {
      dumpIceStats(pc, label).catch((err: unknown) => console.error(`[ice ${label}] stats dump failed`, err));
    }
  });
}

// Підсумок кандидатів у SDP іншої сторони: чи доїхав srflx
export function logRemoteCandidates(sdp: string, label: string): void {
  const types: Record<string, number> = {};
  for (const line of sdp.split(/\r?\n/)) {
    const match = /^a=candidate:.* typ (\w+)/.exec(line);
    if (match) {
      types[match[1]] = (types[match[1]] ?? 0) + 1;
    }
  }
  console.log(`[ice ${label}] remote SDP candidates`, types);
}

// Пари кандидатів: запити йдуть, а відповідей нема → фільтрує NAT/фаєрвол; немає srflx-пар → проблема зі STUN
export async function dumpIceStats(pc: RTCPeerConnection, label: string): Promise<void> {
  const stats = [...(await pc.getStats()).values()] as IceStat[];
  const byId = new Map(stats.map((s) => [s.id, s]));
  const describe = (s: IceStat | undefined): string =>
    s ? `${s.candidateType ?? '?'} ${s.protocol ?? ''} ${s.address ?? s.ip ?? '?'}:${s.port ?? '?'}` : '?';

  console.warn(`[ice ${label}] state: ice=${pc.iceConnectionState} connection=${pc.connectionState} gathering=${pc.iceGatheringState}`);
  const pairs = stats.filter((s) => s.type === 'candidate-pair');
  console.warn(`[ice ${label}] ${pairs.length} candidate pairs`);
  pairs.forEach((p) =>
    console.warn(
      `[ice ${label}] pair ${describe(byId.get(p.localCandidateId ?? ''))} -> ${describe(byId.get(p.remoteCandidateId ?? ''))}` +
        ` state=${p.state} reqSent=${p.requestsSent} respRecv=${p.responsesReceived} reqRecv=${p.requestsReceived} respSent=${p.responsesSent}`,
    ),
  );
  console.table(
    stats
      .filter((s) => s.type === 'candidate-pair')
      .map((p) => ({
        local: describe(byId.get(p.localCandidateId ?? '')),
        remote: describe(byId.get(p.remoteCandidateId ?? '')),
        state: p.state,
        nominated: p.nominated,
        reqSent: p.requestsSent,
        respRecv: p.responsesReceived,
        reqRecv: p.requestsReceived,
        respSent: p.responsesSent,
        rttMs: p.currentRoundTripTime !== undefined ? Math.round(p.currentRoundTripTime * 1000) : null,
      })),
  );
  console.table(
    stats
      .filter((s) => s.type === 'local-candidate' || s.type === 'remote-candidate')
      .map((s) => ({ side: s.type, candidate: describe(s) })),
  );
}
// Debug: end
