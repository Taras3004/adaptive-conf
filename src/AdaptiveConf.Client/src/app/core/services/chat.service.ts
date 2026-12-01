import { Injectable, signal } from '@angular/core';
import {
  HubConnection,
  HubConnectionBuilder,
  HubConnectionState,
  LogLevel,
} from '@microsoft/signalr';

@Injectable({ providedIn: 'root' })
export class ChatService {
  public messages = signal<string[]>([]);

  connection: HubConnection = new HubConnectionBuilder()
    .withUrl('http://localhost:5150/hub')
    .configureLogging(LogLevel.Information)
    .build();

  constructor() {
    this.connection.on('messageReceived', (username: string, message: string) => {
      this.messages.update((curr) => [...curr, message]);
    });
  }

  async start(): Promise<void> {
    try {
      await this.connection.start();
      console.assert(this.connection.state === HubConnectionState.Connected);
      console.log('SignalR Connected.');
    } catch (err) {
      console.assert(this.connection.state === HubConnectionState.Disconnected);
      console.log(err);
      setTimeout(() => this.start(), 5000);
    }
  }

  async sendMessage(message: string): Promise<void> {
    const user = `User-${Math.random() * 1000}:`;

    try {
      await this.connection.invoke('NewMessage', user, message);
    } catch (err) {
      console.error(err);
    }
  }
}
