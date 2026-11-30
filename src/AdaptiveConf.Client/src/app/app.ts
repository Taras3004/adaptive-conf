import { Component, signal } from '@angular/core';
import { ChatComponent } from './shared/components/chat.component';

@Component({
  imports: [ChatComponent],
  selector: 'app-root',
  styleUrl: './app.css',
  templateUrl: './app.html',
})
export class App {
  protected readonly title = signal('AdaptiveConf.Client');
}
