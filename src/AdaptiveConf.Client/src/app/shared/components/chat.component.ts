import { Component, inject, OnInit } from '@angular/core';
import { ChatService } from '../../core/services/chat.service';

@Component({
  templateUrl: 'chat.component.html',
  selector: 'chat-component',
})
export class ChatComponent implements OnInit {
  chatService = inject(ChatService);

  ngOnInit(): void {
    this.chatService
      .start()
      .then()
      .catch(() => {
        console.log('error');
        throw new Error('Exception during starup');
      });
  }

  async onSendMessage(message: string) {
    await this.chatService.sendMessage(message);
  }
}
