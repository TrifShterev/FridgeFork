// The bundle is a build output (npm run build writes functions-dist/edge.mjs), so it is declared here for the type check.
declare module '*/functions-dist/edge.mjs' {
  const handlers: import('../src/edge/types').EdgeHandlers;
  export default handlers;
}
