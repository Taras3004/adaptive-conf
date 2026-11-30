import { Injectable, signal } from '@angular/core';
import { HubConnection, HubConnectionBuilder } from '@microsoft/signalr';

export interface ChatMessage {
  username: string;
  message: string;
}

@Injectable({ providedIn: 'root' })
export class ChatService {
  private readonly connection: HubConnection = new HubConnectionBuilder()
    .withUrl('http://localhost:5150/hub')
    .withAutomaticReconnect()
    .build();

  readonly messages = signal<ChatMessage[]>([]);

  constructor() {
    // сервер викликає клієнта за назвою "messageReceived"
    this.connection.on('messageReceived', (username: string, message: string) => {
      this.messages.update((list) => [...list, { username, message }]);
    });
  }

  start(): Promise<void> {
    return this.connection.start();
  }

  send(username: string, message: string): Promise<void> {
    // викликаємо метод хаба NewMessage
    return this.connection.invoke('NewMessage', username, message);
  }
}
