<!-- What somebody can do when a finding is true and they do not want it. It gets the question and says nothing to anybody. -->
<script lang="ts">
  import { tick } from 'svelte';
  import { wholeIntoSight } from './motion.ts';
  import type { Finding } from './read.ts';
  import Text from './Text.svelte';
  import { words } from './words.ts';

  interface Props {
    question: Finding;
  }
  const { question }: Props = $props();
  let open = $state(false);
  let box = $state<HTMLElement>();
  const toggle = async (): Promise<void> => {
    open = !open;
    if (open) {
      await tick();
      if (box) {
        wholeIntoSight(box);
      }
    }
  };
</script>

<div class="not-wanted">
  <button type="button" class="link" aria-expanded={open} onclick={() => void toggle()}>{words.notWanted.line}</button>
  <div class="not-wanted-box" bind:this={box} hidden={!open}>
    <p><b>{words.notWanted.then}</b></p>
    {#if question.todo !== null}<p><Text text={question.todo} /></p>{/if}
    <p class="small">{words.notWanted.note}</p>
  </div>
</div>
