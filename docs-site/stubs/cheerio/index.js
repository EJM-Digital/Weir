// Only Docusaurus' blog feeds use cheerio, and this site has no blog. Adding one means bringing the real package back.
exports.load = () => {
  throw new Error(
    "cheerio is left out of this site because it has no blog: remove the cheerio override in package.json to add one.",
  );
};
