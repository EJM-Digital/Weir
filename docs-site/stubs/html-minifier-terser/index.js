// Docusaurus loads html-minifier-terser whichever minifier it uses. This site uses the SWC one (future.faster in
// docusaurus.config.ts), so nothing here ever runs; if that setting is lost the build stops here rather than going on.
exports.minify = () => {
  throw new Error(
    "html-minifier-terser is left out of this site: keep future.faster.swcHtmlMinimizer on in docusaurus.config.ts.",
  );
};
