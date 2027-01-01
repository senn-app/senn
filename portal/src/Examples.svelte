<!-- The links to the other data files, for a page that holds several. -->
<script lang="ts">
  import { words } from './words.ts';

  interface Props {
    name: string;
  }
  const { name }: Props = $props();
</script>

<nav class="examples" aria-labelledby="show">
  <p id="show">{words.show}</p>
  <ul>
    {#each Object.entries(words.visits) as [file, label] (file)}
      <li><a href="?data={file}" aria-current={file === name ? 'page' : undefined}>{label}</a></li>
    {/each}
  </ul>
</nav>
