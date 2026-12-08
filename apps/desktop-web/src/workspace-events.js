const source = new EventSource("/api/events?surface=1");
let restart = true;
source.addEventListener("surface", ({ data }) => postMessage({ surface: data }));

source.onopen = () => {
  restart = true;
};

source.onerror = () => postMessage({ connected: false });

source.onmessage = ({ data }) => {
  const events = JSON.parse(data);
  postMessage({ events, restart, ...(restart && { connected: true }) });
  restart = false;
};
