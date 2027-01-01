<!-- A part that opens with a tap on its title. -->
<script lang="ts">
  import type { Snippet } from 'svelte';
  import { slide } from 'svelte/transition';
  import { quick } from './motion.ts';

  interface Props {
    title: string;
    children: Snippet;
  }
  const { title, children }: Props = $props();
  let open = $state(false);
</script>

<div class="fold">
  <button type="button" class="fold-button" aria-expanded={open} onclick={() => { open = !open; }}><span>{title}</span></button>
  {#if open}
    <div class="inner" transition:slide={quick()}>{@render children()}</div>
  {/if}
</div>
