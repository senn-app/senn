<!-- The line to type on the server, with a button that copies it. A browser can refuse that. Then the line is marked, and the
     person copies it. -->
<script lang="ts">
  import { ownWords } from './own-words.ts';
  import Text from './Text.svelte';

  interface Props {
    line: string;
  }
  const { line }: Props = $props();

  let shown: HTMLElement | undefined = $state();
  let said = $state('');

  const copy = async (): Promise<void> => {
    try {
      await navigator.clipboard.writeText(line);
      said = ownWords.copied;
    } catch {
      if (shown) {
        getSelection()?.selectAllChildren(shown);
      }
      said = ownWords.notCopied;
    }
  };
</script>

<div class="command">
  <code bind:this={shown}>{line}</code>
  <button type="button" class="save" onclick={() => void copy()}>{ownWords.copy}</button>
</div>
<!-- Always this sentence. What somebody typed never comes into the line. -->
<p class="small"><Text text={ownWords.reason} /></p>
<!-- It is there from the start, so that a screen reader says what comes into it. -->
<p class="small copied" role="status">{said}</p>
