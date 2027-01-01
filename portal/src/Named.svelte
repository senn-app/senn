<!-- A name in a sentence, with a line around it. The signs at it, such as a full stop or a bracket, never stand alone on another line. -->
<script lang="ts">
  import Name from './Name.svelte';

  interface Props {
    name: string;
    before: string;
    behind: string;
  }
  const { name, before, behind }: Props = $props();
</script>

<span class="kept">{before}<span class="named"><Name {name} /></span>{behind}</span>
