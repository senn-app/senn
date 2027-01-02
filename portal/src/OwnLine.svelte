<!-- The command to run on the server, with a button that copies it. A browser can refuse that. Then the command is marked, and the
     person copies it. -->
<script lang="ts">
  import { ownWords } from './own-words.ts';
  import Text from './Text.svelte';

  interface Props {
    line: string;
  }
  const { line }: Props = $props();

  let shown: HTMLElement | undefined = $state();
  let button: HTMLButtonElement | undefined = $state();
  let said = $state('');

  const fromClipboard = async (): Promise<boolean> => {
    try {
      await navigator.clipboard.writeText(line);
      return true;
    } catch {
      return false;
    }
  };
  const fromSelection = (): boolean => {
    if (shown) {
      getSelection()?.selectAllChildren(shown);
    }
    try {
      return document.execCommand('copy');
    } catch {
      return false;
    }
  };
  const copy = async (): Promise<void> => {
    button?.focus();
    const done = await fromClipboard() || fromSelection();
    const finger = matchMedia('(pointer: coarse)').matches;
    if (done || finger) {
      getSelection()?.removeAllRanges();
    }
    said = done ? ownWords.copied : finger ? ownWords.holdCopy : ownWords.notCopied;
  };
</script>

<div class="command">
  <code bind:this={shown}>{line}</code>
  <button bind:this={button} type="button" class="save" onclick={() => void copy()}>{ownWords.copy}</button>
</div>
<!-- It is there from the start, so that a screen reader says what comes into it. -->
<p class="small copied" role="status">{said}</p>
<!-- Always this sentence. What somebody typed never comes into the line. -->
<p class="small reason"><Text text={ownWords.reason} /></p>
