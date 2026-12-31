// Writes what somebody says into a text field, with the speech recognition of the browser.

const problems = {
  'not-allowed': 'The browser may not use the microphone. Allow it in the settings of this page.',
  'service-not-allowed': 'This browser does not allow speech recognition.',
  'audio-capture': 'No microphone was found.',
  'network': 'The speech recognition of the browser could not be reached.',
  'language-not-supported': 'The browser does not understand this language. Choose another one under Appearance.',
  'no-speech': 'Nothing was heard.',
};

export const canListen = () => Boolean(window.SpeechRecognition ?? window.webkitSpeechRecognition);

/**
 * Starts listening and adds the words after the text that is already in the field.
 * @param onEnd called once, with a problem to show or an empty text
 * @returns a function that stops at once; words that arrive later are ignored
 */
export function listen(field, language, onEnd) {
  const recognition = new (window.SpeechRecognition ?? window.webkitSpeechRecognition)();
  recognition.lang = language || navigator.language;
  recognition.continuous = true;
  recognition.interimResults = true;

  const before = field.value && !/\s$/.test(field.value) ? `${field.value} ` : field.value;
  let problem = '';
  let done = false;
  const finish = () => {
    if (done) return;
    done = true;
    field.removeEventListener('input', stop);
    onEnd(problem);
  };
  const stop = () => {
    finish();
    recognition.abort();
  };

  recognition.onresult = event => {
    if (done) return;
    // Every event brings all sentences so far, and the last one can still change.
    const words = [...event.results].map(result => result[0].transcript.trim()).filter(Boolean).join(' ');
    field.value = before + words;
    field.scrollTop = field.scrollHeight;
  };
  recognition.onerror = event => { if (event.error !== 'aborted') problem = problems[event.error] ?? 'Speech recognition failed.'; };
  recognition.onend = finish;
  field.addEventListener('input', stop); // Somebody types: from here on, the text is theirs.
  recognition.start();
  return stop;
}
