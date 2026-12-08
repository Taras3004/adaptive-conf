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
    const timer = setTimeout(done, timeoutMs);
    pc.addEventListener('icegatheringstatechange', onChange);
  });
}

export function waitForOpen(channel: RTCDataChannel, timeoutMs: number): Promise<void> {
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
      reject(new Error(`Control channel did not open in ${timeoutMs / 1000} s (probably NAT)`));
    }, timeoutMs);
    channel.addEventListener('open', onOpen);
    channel.addEventListener('close', onClose);
  });
}

export function shortId(id: string): string {
  return id.substring(0, 8);
}
