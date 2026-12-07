window.eseventsGroupDrafts = {
    load: key => sessionStorage.getItem(key) || "[]",
    save: (key, value) => sessionStorage.setItem(key, value)
};
