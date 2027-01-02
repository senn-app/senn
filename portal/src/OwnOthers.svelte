<!-- The findings that no other tile names, behind a tile of their own. -->
<script lang="ts">
  import { slide } from 'svelte/transition';
  import { quick } from './motion.ts';
  import { ownWords } from './own-words.ts';
  import OwnKinds from './OwnKinds.svelte';
  import type { View } from './read.ts';
  import { words } from './words.ts';

  interface Props {
    view: View;
    onrow: (index: number) => void;
  }
  const { view, onrow }: Props = $props();
  let isOpen = $state(false);
  const toggle = (): void => {
    isOpen = !isOpen;
  };
</script>

<div class="tiles others-tile" data-part="numbers">
  <button type="button" class="tile wide" id="tile-others" aria-expanded={isOpen} onclick={toggle}>
    <span class="label">{ownWords.others}</span>
    <span class="number">{view.unnamed.length}</span>
    <span class="label tile-note">{ownWords.othersNote}</span>
  </button>
</div>
{#if isOpen}
  <div class="behind box" role="region" aria-labelledby="others-title" id="others" data-part="numbers" transition:slide={quick()}>
    <div class="behind-head">
      <h3 id="others-title">{ownWords.others}</h3>
      <button type="button" class="link" onclick={toggle}>{words.close}</button>
    </div>
    <OwnKinds {view} {onrow} />
  </div>
{/if}
