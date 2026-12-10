import { Injectable, signal } from '@angular/core';

const Width = 640;
const Height = 360;
const SyntheticFps = 15;

// Локальний потік користувача. Потік є завжди (камера або синтетичний), бо схема узгодження в PeerManager
// очікує, що кожна сторона має аудіо- і відеотрек.
@Injectable({ providedIn: 'root' })
export class LocalMediaService {
  readonly stream = signal<MediaStream | null>(null);
  readonly source = signal<'camera' | 'synthetic' | null>(null);

  // Mute/unmute: трек лишається в з'єднаннях (без повторного узгодження), лише перестає нести сигнал
  // (тиша / чорний кадр). Relay пересилає той самий трек, тож вимкнення діє для всіх учасників.
  readonly audioEnabled = signal(true);
  readonly videoEnabled = signal(true);

  // Задається з UI до create/join
  synthetic = false;
  label = '';

  private pending: Promise<MediaStream> | null = null;
  private stopSynthetic: (() => void) | null = null;

  getStream(): Promise<MediaStream> {
    this.pending ??= this.acquire();
    return this.pending;
  }

  setAudioEnabled(enabled: boolean): void {
    this.audioEnabled.set(enabled);
    this.stream()?.getAudioTracks().forEach((track) => (track.enabled = enabled));
  }

  setVideoEnabled(enabled: boolean): void {
    this.videoEnabled.set(enabled);
    this.stream()?.getVideoTracks().forEach((track) => (track.enabled = enabled));
  }

  // Після виходу з кімнати: звільнити камеру; наступний create/join отримає потік заново
  async stop(): Promise<void> {
    const pending = this.pending;
    this.pending = null;
    this.stream.set(null);
    this.source.set(null);
    this.audioEnabled.set(true);
    this.videoEnabled.set(true);

    if (pending) {
      (await pending).getTracks().forEach((track) => track.stop());
    }
    this.stopSynthetic?.();
    this.stopSynthetic = null;
  }

  private async acquire(): Promise<MediaStream> {
    let stream: MediaStream;

    if (this.synthetic) {
      stream = this.createSynthetic();
    } else {
      try {
        stream = await navigator.mediaDevices.getUserMedia({
          audio: true,
          video: { width: Width, height: Height },
        });
        this.source.set('camera');
      } catch (err) {
        // Камера зайнята іншим вікном / немає дозволу — тест має працювати все одно
        console.warn('getUserMedia failed, using synthetic stream', err);
        stream = this.createSynthetic();
      }
    }

    stream.getAudioTracks().forEach((track) => (track.enabled = this.audioEnabled()));
    stream.getVideoTracks().forEach((track) => (track.enabled = this.videoEnabled()));
    this.stream.set(stream);
    return stream;
  }

  private createSynthetic(): MediaStream {
    const canvas = document.createElement('canvas');
    canvas.width = Width;
    canvas.height = Height;
    const context = canvas.getContext('2d');
    const hue = Math.floor(Math.random() * 360);

    const draw = (): void => {
      if (!context) {
        return;
      }
      context.fillStyle = `hsl(${hue}, 40%, 30%)`;
      context.fillRect(0, 0, Width, Height);
      context.fillStyle = 'white';
      context.font = '32px monospace';
      context.fillText(this.label || 'synthetic', 20, 60);
      context.fillText(new Date().toISOString().substring(11, 23), 20, 110);
    };
    draw();
    const timer = setInterval(draw, 1000 / SyntheticFps);

    const audioContext = new AudioContext();
    const oscillator = audioContext.createOscillator();
    const gain = audioContext.createGain();
    const destination = audioContext.createMediaStreamDestination();
    gain.gain.value = 0; // тиша
    oscillator.connect(gain).connect(destination);
    oscillator.start();

    this.stopSynthetic = () => {
      clearInterval(timer);
      audioContext.close().catch((err: unknown) => console.warn('AudioContext close failed', err));
    };

    this.source.set('synthetic');
    return new MediaStream([...canvas.captureStream(SyntheticFps).getVideoTracks(), ...destination.stream.getAudioTracks()]);
  }
}
