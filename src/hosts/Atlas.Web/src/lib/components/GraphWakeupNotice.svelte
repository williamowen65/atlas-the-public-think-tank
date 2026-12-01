<!--
  @component
  GraphWakeupNotice: Explains a slow initial Discovery response with a decorative sketch of the Atlas
  node graph. The graph is illustrative and never reports request progress.
-->
<script lang="ts">
  let {
    message,
    databaseResuming = false,
  }: {
    /** Current truthful wait or database-resume message. */
    message: string;
    /** Adds the explicit free-tier context and optional project-support information. */
    databaseResuming?: boolean;
  } = $props();
</script>

<section class="wakeup">
  <svg class="graph" viewBox="0 0 720 276" aria-hidden="true" focusable="false">
    <g class="distant distant-left">
      <path d="M82 45v43m0 0L42 124m40-36 40 36M42 124v34m0-34 25 34m55-34v34m0-34-25 34" />
      <circle cx="82" cy="45" r="8" /><circle cx="82" cy="88" r="7" />
      <circle cx="42" cy="124" r="6" /><circle cx="82" cy="124" r="6" /><circle cx="122" cy="124" r="6" />
      <circle cx="42" cy="158" r="5" /><circle cx="67" cy="158" r="5" /><circle cx="97" cy="158" r="5" /><circle cx="122" cy="158" r="5" />
    </g>

    <g class="distant distant-right">
      <path d="M638 45v43m0 0-40 36m40-36 40 36m-80 0v34m0-34 25 34m55-34v34m0-34-25 34" />
      <circle cx="638" cy="45" r="8" /><circle cx="638" cy="88" r="7" />
      <circle cx="598" cy="124" r="6" /><circle cx="638" cy="124" r="6" /><circle cx="678" cy="124" r="6" />
      <circle cx="598" cy="158" r="5" /><circle cx="623" cy="158" r="5" /><circle cx="653" cy="158" r="5" /><circle cx="678" cy="158" r="5" />
    </g>

    <g class="main-graph">
      <g class="edges">
        <path class="edge edge-1" d="M360 35 240 115M360 35v80M360 35l120 80" />
        <path class="edge edge-2" d="M240 115 195 180M240 115l45 65M360 115l-30 65M360 115l30 65M480 115l-45 65M480 115l45 65" />
        <path class="edge edge-3" d="M195 180 180 230M195 180l15 50M285 180l-15 50M285 180l15 50M330 180l-15 50M330 180l15 50M390 180l-15 50M390 180l15 50M435 180l-15 50M435 180l15 50M525 180l-15 50M525 180l15 50" />
      </g>
      <g class="nodes">
        <circle class="node root root-a" cx="360" cy="35" r="12" />
        <circle class="node child child-a" cx="240" cy="115" r="9" />
        <circle class="node child child-b" cx="360" cy="115" r="9" />
        <circle class="node child child-c" cx="480" cy="115" r="9" />
        <circle class="node grandchild grandchild-a" cx="195" cy="180" r="7" />
        <circle class="node grandchild grandchild-b" cx="285" cy="180" r="7" />
        <circle class="node grandchild grandchild-c" cx="330" cy="180" r="7" />
        <circle class="node grandchild grandchild-d" cx="390" cy="180" r="7" />
        <circle class="node grandchild grandchild-e" cx="435" cy="180" r="7" />
        <circle class="node grandchild grandchild-f" cx="525" cy="180" r="7" />
        <circle class="node leaf leaf-a" cx="180" cy="230" r="5" /><circle class="node leaf leaf-b" cx="210" cy="230" r="5" />
        <circle class="node leaf leaf-c" cx="270" cy="230" r="5" /><circle class="node leaf leaf-d" cx="300" cy="230" r="5" />
        <circle class="node leaf leaf-e" cx="315" cy="230" r="5" /><circle class="node leaf leaf-f" cx="345" cy="230" r="5" />
        <circle class="node leaf leaf-g" cx="375" cy="230" r="5" /><circle class="node leaf leaf-h" cx="405" cy="230" r="5" />
        <circle class="node leaf leaf-i" cx="420" cy="230" r="5" /><circle class="node leaf leaf-j" cx="450" cy="230" r="5" />
        <circle class="node leaf leaf-k" cx="510" cy="230" r="5" /><circle class="node leaf leaf-l" cx="540" cy="230" r="5" />
      </g>
      <circle class="spark" cx="360" cy="83" r="18" />
    </g>
  </svg>

  <div class="copy">
    <div role="status" aria-live="polite" aria-atomic="true">
      <h2>{databaseResuming ? 'Atlas is waking up' : 'Getting Atlas ready'}</h2>
      <p>{message}</p>
    </div>
    {#if databaseResuming}
      <p class="hosting-note">This site currently uses free-tier hosting, which can take longer to wake.</p>
      <p class="support-copy">
        Atlas is an independent, unpaid project. If you believe in what it could become, visit the
        <a href="/support">Support Atlas page</a> for current ways to help.
      </p>
      <details>
        <summary>About donations and hosting</summary>
        <p>
          Donations are not open yet. When available, they will be optional and help support future
          development and hosting. They will not unlock features or speed up your current load. Any
          move to paid hosting would be a separate decision based on sustainable funding.
        </p>
      </details>
    {/if}
  </div>
</section>

<style>
  .wakeup {
    max-width: 48rem;
    margin: 1rem auto 1.5rem;
    padding: clamp(1rem, 3vw, 1.75rem);
    border: 1px solid var(--atlas-border);
    border-radius: 1rem;
    background: var(--atlas-surface);
    color: var(--atlas-text);
    text-align: center;
  }

  .graph {
    display: block;
    width: min(100%, 38rem);
    height: auto;
    max-height: 13rem;
    margin: 0 auto .5rem;
    overflow: visible;
  }

  .graph path {
    fill: none;
    stroke: var(--atlas-accent);
    stroke-width: 1.7;
    stroke-linecap: round;
    stroke-linejoin: round;
  }

  .distant { opacity: .14; }
  .distant circle { fill: var(--atlas-accent); }
  .distant path { stroke-width: 1.3; }
  .main-graph .node { fill: var(--atlas-accent); stroke: var(--atlas-surface); stroke-width: 2; }
  .main-graph .root { fill: #4f9ca0; }
  .main-graph .child { fill: #5c8da9; }
  .main-graph .child-c { fill: #c08b4d; }
  .main-graph .grandchild { fill: #4f9ca0; }
  .main-graph .leaf { opacity: .82; }
  .main-graph .edges { opacity: .42; }
  .main-graph .edge-1 { animation: edge-awake .9s ease-out both; }
  .main-graph .edge-2 { animation: edge-awake .9s .45s ease-out both; }
  .main-graph .edge-3 { animation: edge-awake .9s .8s ease-out both; }

  .node { opacity: .2; transform-box: fill-box; transform-origin: center; animation: node-awake .8s ease-out both; }
  .root-a { animation-delay: .05s; }
  .child-a { animation-delay: .65s; }
  .child-b { animation-delay: .8s; }
  .child-c { animation-delay: .95s; }
  .grandchild-a, .grandchild-b { animation-delay: 1.1s; }
  .grandchild-c, .grandchild-d { animation-delay: 1.2s; }
  .grandchild-e, .grandchild-f { animation-delay: 1.3s; }
  .leaf-a, .leaf-b, .leaf-c, .leaf-d { animation-delay: 1.45s; }
  .leaf-e, .leaf-f, .leaf-g, .leaf-h { animation-delay: 1.55s; }
  .leaf-i, .leaf-j, .leaf-k, .leaf-l { animation-delay: 1.65s; }
  .spark {
    fill: var(--atlas-accent);
    opacity: .12;
    animation: spark-breathe 4s 2s ease-in-out infinite;
  }

  .copy { max-width: 39rem; margin: 0 auto; }
  h2 { margin: .25rem 0 .4rem; font-size: clamp(1.3rem, 3vw, 1.7rem); }
  p { margin: 0; color: var(--atlas-muted); line-height: 1.5; }
  .hosting-note { margin-top: .45rem; }
  .support-copy { margin-top: .85rem; font-size: .92rem; }
  details { margin: .65rem auto 0; font-size: .9rem; }
  summary { color: var(--atlas-accent); cursor: pointer; text-underline-offset: .16em; }
  details p { max-width: 35rem; margin: .5rem auto 0; font-size: .92rem; }
  a { color: var(--atlas-accent); font-weight: 650; text-underline-offset: .16em; }

  @keyframes node-awake {
    from { opacity: .16; transform: scale(.72); }
    to { opacity: 1; transform: scale(1); }
  }
  @keyframes edge-awake {
    from { opacity: .1; }
    to { opacity: 1; }
  }
  @keyframes spark-breathe {
    0%, 100% { opacity: .12; transform: scale(.8); }
    50% { opacity: .38; transform: scale(1.16); }
  }

  @media (prefers-reduced-motion: reduce) {
    .node, .main-graph .edge-1, .main-graph .edge-2, .main-graph .edge-3, .spark {
      animation: none;
      opacity: 1;
      transform: none;
    }
    .spark { opacity: .18; }
  }
</style>
