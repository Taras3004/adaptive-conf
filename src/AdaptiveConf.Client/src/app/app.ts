import { Component } from '@angular/core';
import { ConferenceComponent } from './shared/components/conference.component';

@Component({
  imports: [ConferenceComponent],
  selector: 'app-root',
  styleUrl: './app.css',
  templateUrl: './app.html',
})
export class App {}
