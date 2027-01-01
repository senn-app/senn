<!-- A row of the map, or what a row leads to, in a box: a port by its number, and everything else by its name. -->
<script lang="ts">
  import Name from './Name.svelte';
  import type { Row } from './read.ts';
  import { say, words } from './words.ts';

  interface Props {
    name: string;
    appKind: Row['appKind'];
    port: Row['port'];
  }
  const { name, appKind, port }: Props = $props();
</script>

{#if port}{say(words.port, { number: port.number })}{#if port.protocol !== 'tcp'}{' '}<small>{port.protocol}</small>{/if}{:else}<Name {name} {appKind} />{/if}
