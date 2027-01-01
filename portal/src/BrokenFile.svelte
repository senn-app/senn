<script lang="ts">
  import { brokenWhy } from './broken.ts';
  import type { Broken } from './broken.ts';
  import Say from './Say.svelte';
  import { words } from './words.ts';

  interface Props {
    broken: Broken;
  }
  const { broken }: Props = $props();
</script>

<section class="broken">
  <h1>{words.broken}</h1>
  <p><Say phrase={brokenWhy(broken)} /></p>
</section>
