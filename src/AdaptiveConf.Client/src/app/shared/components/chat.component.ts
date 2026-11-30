import { Component, OnInit, inject } from '@angular/core';
import { ChatService } from '../../core/services/chat.service';

@Component({
  selector: 'app-chat',
  template: `
    <div class="messages">
      @for (m of chat.messages(); track $index) {
        <div>
          <b>{{ m.username }}:</b> {{ m.message }}
        </div>
      }
    </div>
    <div class="input-zone">
      <label for="tbMessage">Message:</label>
      <input #input id="tbMessage" class="input-zone-input" type="text" />
      <button (click)="send(input)">Send</button>
    </div>
  `,
})
export class ChatComponent implements OnInit {
  protected readonly chat = inject(ChatService);
  private readonly username = 'user-' + Math.floor(Math.random() * 1000);

  ngOnInit() {
    this.chat.start().catch(console.error);
  }

  send(input: HTMLInputElement) {
    this.chat.send(this.username, input.value).catch(console.error);
    input.value = '';
  }
}
